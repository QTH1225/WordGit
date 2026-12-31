// WordGit for Microsoft Word (macOS) — task pane.
//
// The pane is served by the local WordGit service (same origin as /api/v1), so it talks to the
// kernel directly: the token is delivered by /word-addin/config.js. The document itself is read
// from disk by the kernel; Word only contributes its saved path (Office.context.document.url) and
// the "save first" call before committing or restoring.
(function () {
  "use strict";

  var BOOT = window.WORDGIT_BOOT || {};
  var TOKEN = BOOT.token || "";
  var ROW_H = 80, LANE = 14, LEFT = 12;
  var LANE_COLORS = ["#3370ff", "#2ea121", "#f0820f", "#c71585", "#008b8b", "#8a2be2"];

  var els = {};
  var state = {
    path: "", status: null, busy: false, toastTimer: 0, modalOk: null, modalCancel: null, mergeCtx: null,
    view: "graph",
    capabilities: { comments: false, revisions: false, openDocument: false },
    historyQuery: "", historyBranch: "all", selectedRevs: [],
    workspace: { folder: "", root: "", children: {}, expanded: {}, selected: "", project: null, loading: false },
    overview: { data: null, loading: false, checked: {} },
    reviews: { doc: "", comments: [], revisions: [], commentsUnsupported: false, revisionsUnsupported: false, filter: "all", error: "" },
    settings: null, pendingAction: ""
  };

  // ---- helpers ------------------------------------------------------------------------------

  function $(id) { return document.getElementById(id); }

  function esc(value) {
    return String(value == null ? "" : value).replace(/[&<>"']/g, function (c) {
      return { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c];
    });
  }

  function baseName(path) {
    var parts = String(path || "").split(/[\\/]/);
    return parts[parts.length - 1] || String(path || "");
  }

  function errorText(error) {
    if (!error) return "未知错误";
    return String(error.message || error.description || error);
  }

  function delay(ms) { return new Promise(function (resolve) { setTimeout(resolve, ms); }); }

  function isReviewSource(ref) { return String(ref || "").indexOf("refs/wordgit/reviews/") === 0; }

  // 把文件读成 base64 分块拼接（避免一次 apply 参数过多）
  function bufferToBase64(buffer) {
    var bytes = new Uint8Array(buffer);
    var chunks = [];
    for (var i = 0; i < bytes.length; i += 0x8000) {
      chunks.push(String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000)));
    }
    return btoa(chunks.join(""));
  }

  async function api(path, body) {
    var response;
    try {
      response = await fetch("/api/v1/" + path, {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-WordGit-Token": TOKEN },
        body: JSON.stringify(body || {})
      });
    } catch (networkError) {
      var offline = new Error("无法连接 WordGit 本地服务（" + location.host + "）。请确认 wordgit serve 正在运行后点右上角刷新。");
      offline.code = "offline";
      throw offline;
    }
    var data = null;
    try { data = await response.json(); } catch (e) { data = null; }
    if (!response.ok) {
      var failure = new Error((data && data.error) || ("服务返回 HTTP " + response.status));
      failure.code = data && data.code;
      failure.hint = data && data.hint;
      failure.status = response.status;
      throw failure;
    }
    return data || {};
  }

  function describeError(error) {
    var text = errorText(error);
    if (error && error.hint) text += "\n提示：" + error.hint;
    return text;
  }

  function isBindingConflict(error) {
    return !!error && error.code === "binding_conflict";
  }

  // Word for Mac 保存时会重写文档（换 inode，并可能补上 w:rsidRoot），内核的文件身份校验会因此把
  // 同一份稿子当成「另一份文档」而拒绝提交。这里给一个明确的恢复入口：确认仍是同一份稿件时重新沿用原历史。
  async function inheritBinding() {
    if (state.busy || !state.path) return;
    setBusy(true);
    clearBanner();
    try {
      var listed = await api("storage/bindings", { action: "list", document: state.path });
      await api("storage/bindings", { action: "inherit", document: state.path, token: listed.token || "" });
      setBusy(false);
      toast("已沿用原历史，可以继续提交了");
      await refresh();
    } catch (error) {
      setBusy(false);
      showError(error);
    }
  }

  function showError(error) {
    if (isBindingConflict(error)) {
      setBanner("warn", "Word 保存文档后文件标识变了，WordGit 先暂停使用原历史以免认错稿。如果这仍是同一份稿件，可以重新沿用它。", [
        { label: "仍是这份稿件，沿用原历史", run: inheritBinding }
      ]);
      return;
    }
    setBanner("error", describeError(error));
  }

  // ---- Word bridge --------------------------------------------------------------------------

  function normalizePath(raw) {
    var path = String(raw || "").trim();
    if (!path) return "";
    path = path.replace(/^file:\/\//i, "");
    try { path = decodeURIComponent(path); } catch (e) { /* keep raw */ }
    if (/^\/[A-Za-z]:[\\/]/.test(path)) path = path.slice(1);
    return path;
  }

  function documentPath() {
    var url = "";
    try { url = Office.context.document.url || ""; } catch (e) { url = ""; }
    return normalizePath(url);
  }

  async function saveDocument() {
    await Word.run(async function (context) {
      context.document.save(Word.SaveBehavior.save);
      await context.sync();
    });
  }

  // Word for Mac replaces the saved file asynchronously: the Office.js save call can resolve
  // before the new bytes are on disk. The kernel exposes the file's cheap on-disk stamp so the
  // pane can wait for the write to land (and settle) before committing or restoring.
  function stampKey(stamp) {
    if (!stamp || !stamp.exists) return "missing";
    return [stamp.size, stamp.modifiedNs, stamp.device, stamp.ino].join(":");
  }

  async function readStamp(path) {
    try { return await api("document/stamp", { document: path }); } catch (error) { return null; }
  }

  async function waitForSaveToLand(path, before) {
    var startKey = stampKey(before);
    var lastKey = startKey;
    var start = Date.now();
    var changedAt = 0;
    var deadline = start + 6000;
    while (Date.now() < deadline) {
      await delay(90);
      var stamp = await readStamp(path);
      if (!stamp) continue;
      var key = stampKey(stamp);
      if (key !== lastKey) {
        lastKey = key;
        changedAt = Date.now();
        continue;
      }
      if (changedAt && Date.now() - changedAt >= 300) return; // write finished and stayed stable
      if (!changedAt && Date.now() - start >= 1000) return;   // nothing was pending on disk
    }
  }

  async function saveAndWait(path) {
    var before = path ? await readStamp(path) : null;
    await saveDocument();
    if (before && before.exists) await waitForSaveToLand(path, before);
    else await delay(700);
  }

  async function saveOrExplain() {
    try {
      await saveAndWait(state.path);
    } catch (error) {
      var failure = new Error("无法自动保存文档（" + errorText(error) + "）。请先按 ⌘S 手动保存后重试。");
      failure.local = true;
      throw failure;
    }
  }

  function isWordDocumentPath(path) {
    return /\.(docx|docm|dotx|odt)$/i.test(path);
  }

  // ---- rendering ----------------------------------------------------------------------------

  function setBusy(busy) {
    state.busy = busy;
    [els.commitBtn, els.branchBtn, els.remoteLinkBtn, els.remoteEditBtn, els.remoteFetchBtn, els.remotePullBtn, els.remotePushBtn, els.importReviewBtn, els.mergeBranchBtn]
      .forEach(function (button) { if (button) button.disabled = busy; });
    if (els.refreshBtn) els.refreshBtn.classList.toggle("spin", busy);
    Array.prototype.forEach.call(document.querySelectorAll(".row-actions button"), function (button) {
      button.disabled = busy;
    });
  }

  function toast(message) {
    els.toast.textContent = message;
    els.toast.classList.remove("hidden");
    clearTimeout(state.toastTimer);
    state.toastTimer = setTimeout(function () { els.toast.classList.add("hidden"); }, 2800);
  }

  function clearBanner() {
    els.banner.className = "banner hidden";
    els.banner.innerHTML = "";
  }

  // actions: [{ label, run }]
  function setBanner(kind, text, actions) {
    els.banner.className = "banner banner-info " + kind;
    els.banner.innerHTML = "";
    var message = document.createElement("div");
    message.textContent = text;
    els.banner.appendChild(message);
    if (actions && actions.length) {
      var row = document.createElement("div");
      row.className = "banner-actions";
      actions.forEach(function (action) {
        var button = document.createElement("button");
        button.type = "button";
        button.textContent = action.label;
        button.addEventListener("click", function () { action.run(); });
        row.appendChild(button);
      });
      els.banner.appendChild(row);
    }
    els.banner.classList.remove("hidden");
  }

  function showEmpty(title, text) {
    if (els.graphContent) els.graphContent.classList.add("hidden");
    els.emptyTitle.textContent = title;
    els.emptyText.textContent = text || "";
    els.empty.classList.remove("hidden");
  }

  function showContent() {
    els.empty.classList.add("hidden");
    if (els.graphContent) els.graphContent.classList.remove("hidden");
    els.commitCard.classList.remove("hidden");
    els.collabCard.classList.remove("hidden");
    els.historySec.classList.remove("hidden");
  }

  function laneColor(index) {
    var n = LANE_COLORS.length;
    return LANE_COLORS[((index % n) + n) % n];
  }

  function lanesSvg(row, columns) {
    var width = LEFT * 2 + Math.max(1, columns || row.columns || 1) * LANE;
    var height = ROW_H;
    var parts = ['<svg width="' + width + '" height="' + height + '" viewBox="0 0 ' + width + " " + height + '" aria-hidden="true">'];
    (row.edges || []).forEach(function (edge) {
      var x1 = LEFT + edge.from * LANE, x2 = LEFT + edge.to * LANE;
      var y1 = edge.start * height / 2, y2 = edge.end * height / 2, bend = (y2 - y1) / 2;
      parts.push('<path d="M' + x1 + " " + y1 + " C" + x1 + " " + (y1 + bend) + " " + x2 + " " + (y2 - bend) + " " + x2 + " " + y2 +
        '" stroke="' + laneColor(edge.color) + '" stroke-width="2" fill="none"/>');
    });
    var cx = LEFT + row.node * LANE, color = laneColor(row.node_color);
    if (row.is_head) parts.push('<circle cx="' + cx + '" cy="' + height / 2 + '" r="7.5" stroke="' + color + '" stroke-width="1.6" fill="#ffffff"/>');
    parts.push('<circle cx="' + cx + '" cy="' + height / 2 + '" r="4.2" fill="' + color + '"/>');
    parts.push("</svg>");
    return parts.join("");
  }

  function refsHtml(revision) {
    return (revision.references || []).map(function (ref) {
      var label = String(ref).replace(/^HEAD -> /, "");
      if (label === "HEAD" || !label) return "";
      var isTag = label.indexOf("tag: ") === 0;
      var text = isTag ? label.slice(5) : label;
      var kind = isTag ? "tag" : (label.indexOf("origin/") === 0 ? "remote" : "");
      return '<span class="ref ' + kind + '">' + esc(text) + "</span>";
    }).join("");
  }

  function filteredHistory(status) {
    var history = (status && status.history) || [];
    var query = String(state.historyQuery || "").trim().toLowerCase();
    var branch = state.historyBranch || "all";
    return history.map(function (revision, index) { return { revision: revision, index: index }; }).filter(function (item) {
      var revision = item.revision;
      if (branch !== "all") {
        var refs = (revision.references || []).map(function (ref) { return String(ref).replace(/^HEAD -> /, ""); });
        if (refs.indexOf(branch) < 0) return false;
      }
      if (!query) return true;
      var haystack = [revision.subject || "", revision.message || "", revision.author || "", revision.shortId || "", revision.id || ""].join(" ").toLowerCase();
      return haystack.indexOf(query) >= 0;
    });
  }

  function renderCompareBar() {
    var bar = $("compareBar");
    if (!bar) return;
    var chosen = state.selectedRevs || [];
    if (!chosen.length) { bar.classList.add("hidden"); return; }
    bar.classList.remove("hidden");
    $("compareHint").textContent = chosen.length === 1 ? "已选 1 条提交，再选 1 条可对比" : "已选 2 条提交";
    $("compareSelectedBtn").classList.toggle("hidden", chosen.length !== 2);
  }

  function renderGraph(status) {
    var history = (status && status.history) || [];
    var graph = status.graph || [];
    var head = status.head || null;
    var visible = filteredHistory(status);
    els.countLabel.textContent = history.length
      ? (visible.length === history.length ? visible.length + " 个版本" : visible.length + " / " + history.length + " 个版本")
      : "";
    state.selectedRevs = (state.selectedRevs || []).filter(function (id) {
      return history.some(function (revision) { return revision.id === id; });
    });
    renderCompareBar();
    if (!history.length) {
      els.graph.innerHTML = '<div class="graph-empty">还没有提交记录。写一句说明，点「提交版本」创建第一个版本。<br>每次提交都会保存此刻的文档全文，可随时预览、另存或恢复。</div>';
      return;
    }
    if (!visible.length) {
      els.graph.innerHTML = '<div class="graph-empty">没有符合筛选条件的提交。试试清空搜索词或切换到「全部分支」。</div>';
      return;
    }
    var columns = 1;
    graph.forEach(function (row) { if (row.columns > columns) columns = row.columns; });
    els.graph.innerHTML = visible.map(function (item) {
      var revision = item.revision, index = item.index;
      var row = graph[index] || { columns: 1, node: 0, node_color: 0, is_head: revision.id === head, edges: [] };
      var current = revision.id === head;
      var selected = state.selectedRevs.indexOf(revision.id) >= 0;
      var meta = [
        refsHtml(revision),
        '<span class="short">' + esc(revision.shortId || String(revision.id || "").slice(0, 8)) + "</span>",
        "<span>" + esc(revision.author || "") + "</span>",
        "<span>" + esc(revision.dateText || "") + "</span>"
      ].join(" ");
      return '<div class="commit-row' + (current ? " current" : "") + (selected ? " selected" : "") + '" data-index="' + index + '" data-rev="' + esc(revision.id || "") + '" role="listitem" title="' + esc(revision.message || revision.subject || "") + '">' +
        '<div class="lanes">' + lanesSvg(row, columns) + "</div>" +
        '<div class="commit-main">' +
          '<div class="subject">' + esc(revision.subject || "(无说明)") + "</div>" +
          '<div class="meta">' + meta + "</div>" +
          '<div class="row-actions">' +
            '<button type="button" data-act="preview" data-index="' + index + '">预览</button>' +
            '<button type="button" data-act="diff" data-index="' + index + '">对比</button>' +
            '<button type="button" data-act="export" data-index="' + index + '">另存</button>' +
            '<button type="button" data-act="restore" data-index="' + index + '">恢复</button>' +
          "</div>" +
        "</div>" +
      "</div>";
    }).join("");
  }

  function updateHistoryFilter(status) {
    var select = $("historyFilter");
    if (!select) return;
    var branches = [];
    ((status && status.branches) || []).forEach(function (name) {
      name = String(name).replace(/^refs\/heads\//, "");
      if (String(name).indexOf("refs/remotes/") !== 0 && branches.indexOf(name) < 0) branches.push(name);
    });
    if (branches.indexOf(state.historyBranch) < 0) state.historyBranch = "all";
    select.innerHTML = '<option value="all">全部分支</option>' + branches.map(function (name) {
      return '<option value="' + esc(name) + '">' + esc(name) + "</option>";
    }).join("");
    select.value = state.historyBranch;
  }

  function renderStatus(status) {
    state.status = status;
    var docName = baseName(status.document || state.path);
    els.docName.textContent = docName;
    els.docName.title = status.document || state.path;

    var saved = (status.workingView && status.workingView.saved) || { label: "…", tone: "muted" };
    els.stateChip.textContent = saved.label || "";
    els.stateChip.className = "chip " + (saved.tone || "muted");
    els.stateChip.title = saved.tooltip || "";

    var branch = (status.view && status.view.branch) || { label: "当前分支 " + (status.branch || ""), tone: "normal" };
    els.branchLabel.textContent = branch.label || "";
    els.branchLabel.title = branch.tooltip || (status.branch || "");

    var reminder = status.reminder;
    if (reminder && reminder.label) {
      els.reminder.textContent = reminder.label;
      els.reminder.title = reminder.tooltip || "";
      els.reminder.classList.remove("hidden");
    } else {
      els.reminder.classList.add("hidden");
    }

    updateHistoryFilter(status);
    renderGraph(status);
    renderRemote(status);
    showContent();
    if (state.reviews.doc !== (status.document || state.path)) {
      state.reviews = { doc: status.document || state.path, comments: [], revisions: [], commentsUnsupported: false, revisionsUnsupported: false, filter: "all", error: "" };
    }
    refreshReview(true);
    if (state.view === "overview") refreshOverview();
    else if (state.view === "project" && !state.workspace.folder) initProjectView();
  }

  // Remote origin line + buttons: unlinked shows「关联仓库…」, linked shows 获取 / 拉取 / 推送.
  function renderRemote(status) {
    var remote = status.remote || {};
    var view = (status.view && status.view.remote) || {};
    var linked = !!remote.linked;
    els.remoteCard.classList.remove("hidden");
    els.remoteCaption.textContent = view.label || remote.caption || "尚未关联远程仓库";
    els.remoteCaption.className = "remote-caption" + (linked ? "" : " muted");
    els.remoteCaption.title = view.tooltip || remote.url || "";
    els.remoteEditBtn.classList.toggle("hidden", !linked);
    els.remoteLinkBtn.classList.toggle("hidden", linked);
    [els.remoteFetchBtn, els.remotePullBtn, els.remotePushBtn].forEach(function (button) {
      button.classList.toggle("hidden", !linked);
    });
  }

  function setRemoteBusyLabel(label) {
    els.remoteCaption.textContent = label;
    els.remoteCaption.className = "remote-caption busy";
  }

  // ---- actions ------------------------------------------------------------------------------

  async function refresh(options) {
    options = options || {};
    var path = documentPath();
    state.path = path;
    if (!options.quiet) clearBanner();

    if (!path) {
      els.docName.textContent = "未保存的文档";
      els.docName.title = "";
      showEmpty("这份文档还没有保存到磁盘", "请先按 ⌘S 保存为 .docx 文件（例如「论文-第一章.docx」），再点右上角刷新。\n未保存的新文档没有磁盘路径，无法记录版本。");
      return;
    }
    els.docName.textContent = baseName(path);
    els.docName.title = path;
    if (!isWordDocumentPath(path)) {
      showEmpty("暂不支持这种文件格式", "当前文档是 " + path + "\nWordGit 需要 .docx 格式：请在 Word 里「文件 → 另存为」一份 .docx 后再打开本面板。");
      return;
    }

    if (!options.quiet) setBusy(true);
    try {
      var status = await api("status", { document: path });
      if (state.path !== path) return; // 文档在请求期间被切换
      if (status.session) {
        showEmpty("这是 WordGit 的预览／比较稿", "临时会话稿没有独立的历史。请回到原文档继续操作。");
        return;
      }
      rememberRecent(path);
      renderStatus(status);
      flushPendingAction();
    } catch (error) {
      if (state.path !== path) return;
      var hadStatus = !!state.status;
      state.status = null;
      if (error.code === "offline" && !hadStatus) {
        showEmpty("连接不上 WordGit 本地服务", errorText(error));
      } else if (isBindingConflict(error)) {
        state.status = null;
        showError(error);
        if (!hadStatus) showEmpty("需要确认历史关联", "Word for Mac 保存文档时会重写文件，WordGit 先暂停使用原历史，避免认错稿件。确认还是同一份稿件后，点上方「仍是这份稿件，沿用原历史」即可继续。");
      } else if (hadStatus) {
        showError(error);
      } else {
        showEmpty("读取版本信息失败", describeError(error));
      }
    } finally {
      if (!options.quiet && state.path === path) setBusy(false);
    }
  }

  async function commit() {
    if (state.busy || !state.path) return;
    var message = els.message.value.trim();
    if (!message) {
      els.message.focus();
      els.message.placeholder = "请先写一句提交说明再提交";
      els.message.classList.remove("shake");
      void els.message.offsetWidth;
      els.message.classList.add("shake");
      return;
    }
    setBusy(true);
    clearBanner();
    try {
      await saveOrExplain();
      var body = { document: state.path, message: message };
      var current = state.status;
      if (current && current.head) body.expectedHead = current.head;
      if (current && current.branch) body.expectedBranch = current.branch;
      var result = await api("commit", body);
      els.message.value = "";
      toast(result.message || ("已提交 " + String(result.commit || "").slice(0, 8)));
      setBusy(false);
      await refresh({ quiet: true });
    } catch (error) {
      setBusy(false);
      if (error && error.local) setBanner("error", errorText(error));
      else showError(error);
    }
  }

  async function reveal(path) {
    try { await api("workspace/reveal", { path: path }); } catch (e) { /* 仅提示，不影响主流程 */ }
  }

  function revisionAt(index) {
    var history = (state.status && state.status.history) || [];
    return history[index] || null;
  }

  async function previewRevision(revision) {
    if (state.busy) return;
    setBusy(true);
    clearBanner();
    try {
      var result = await api("version/preview", { document: state.path, revision: revision.id });
      await reveal(result.file);
      toast("已生成预览副本，并在 Finder 中显示");
    } catch (error) {
      showError(error);
    } finally {
      setBusy(false);
    }
  }

  async function exportRevision(revision) {
    if (state.busy) return;
    setBusy(true);
    clearBanner();
    try {
      var result = await api("version/export", { document: state.path, revision: revision.id });
      await reveal(result.file);
      toast(result.message || "已导出到文档所在文件夹");
    } catch (error) {
      showError(error);
    } finally {
      setBusy(false);
    }
  }

  function openModal(options) {
    $("modalTitle").textContent = options.title;
    $("modalBody").innerHTML = options.bodyHtml;
    var error = $("modalError");
    error.textContent = "";
    error.classList.add("hidden");
    var ok = $("modalOk");
    ok.textContent = options.okLabel || "确定";
    ok.className = options.okClass || "primary";
    ok.classList.toggle("hidden", !!options.hideOk);
    $("modalCancel").textContent = options.cancelLabel || "取消";
    state.modalOk = options.onOk || null;
    state.modalCancel = options.onCancel || null;
    $("modal").classList.remove("hidden");
    if (options.onOpen) options.onOpen();
    if (!options.hideOk) ok.focus();
  }

  function closeModal() {
    $("modal").classList.add("hidden");
    state.modalOk = null;
    state.modalCancel = null;
    state.mergeCtx = null;
  }

  function showModalError(message) {
    var error = $("modalError");
    error.textContent = message;
    error.classList.remove("hidden");
  }

  function shakeField(field) {
    if (!field) return;
    field.classList.remove("shake");
    void field.offsetWidth;
    field.classList.add("shake");
    field.focus();
  }

  function askRestore(revision) {
    var bodyHtml =
      "<div>将把文档替换为下面这个历史版本，并记成一次新提交：</div>" +
      '<div class="quote">' + esc(revision.subject || "(无说明)") +
        '<div class="quote-meta">' + esc(revision.shortId || "") + " · " + esc(revision.dateText || "") + " · " + esc(revision.author || "") + "</div></div>" +
      "<div>当前内容会先自动保存为一个「恢复前自动保存」提交，不会丢失。</div>" +
      '<div class="modal-note">恢复写回磁盘后，Word 里显示的仍是恢复前的内容：请立即关闭本文档（不要保存）再重新打开。</div>';
    openModal({
      title: "恢复旧版",
      bodyHtml: bodyHtml,
      okLabel: "恢复",
      okClass: "danger",
      onOk: function () { restoreRevision(revision); }
    });
  }

  function closeDocument() {
    var doc = Office.context && Office.context.document;
    if (doc && typeof doc.close === "function") {
      try { doc.close(); return; } catch (e) { /* fall through */ }
    }
    toast("请按 ⌘W 关闭文档（弹窗询问时选择「不保存」）");
  }

  async function restoreRevision(revision) {
    closeModal();
    setBusy(true);
    clearBanner();
    try {
      await saveOrExplain();
      var prepared = await api("version/restore", { document: state.path, revision: revision.id, author: "" });
      if (prepared.unchanged) {
        toast(prepared.message || "当前内容与该版本完全相同");
        return;
      }
      var done = await api("plan/apply", { plan: prepared.plan });
      setBusy(false);
      await refresh({ quiet: true });
      var lead = (done && done.message) ? done.message + "\n\n" : "";
      setBanner("warn",
        lead + "Word 中显示的仍是恢复前的内容：请立即关闭此文档（不要保存），再重新打开该文件，才能看到恢复后的版本。",
        [{ label: "关闭文档", run: closeDocument }]);
    } catch (error) {
      setBusy(false);
      if (error && error.local) setBanner("error", errorText(error));
      else showError(error);
    } finally {
      if (state.busy) setBusy(false);
    }
  }

  // ---- branches -----------------------------------------------------------------------------

  function localBranches() {
    var all = (state.status && state.status.branches) || [];
    return all.filter(function (name) { return String(name).indexOf("refs/remotes/") !== 0; });
  }

  function branchDialogHtml() {
    var current = (state.status && state.status.branch) || "";
    var rows = localBranches().map(function (name) {
      var isCurrent = name === current;
      return '<div class="br-row' + (isCurrent ? " current" : "") + '">' +
        '<button type="button" class="br-pick" data-branch-pick="' + esc(name) + '"' + (isCurrent ? " disabled" : "") + ">" +
          '<span class="br-name">' + esc(name) + "</span>" +
          (isCurrent ? '<span class="br-badge">当前</span>' : "") +
        "</button>" +
        (isCurrent ? "" : '<button type="button" class="br-merge" data-branch-merge="' + esc(name) + '">合并</button>' +
          '<button type="button" class="br-del" data-branch-del="' + esc(name) + '">删除</button>') +
      "</div>";
    }).join("");
    return '<div class="br-list">' + (rows || '<div class="br-empty">还没有分支</div>') + "</div>" +
      '<div class="br-new">' +
        '<input id="newBranchName" type="text" placeholder="新分支名称，例如 第二章改写" autocomplete="off" spellcheck="false" aria-label="新分支名称">' +
        '<button type="button" class="mini accent" id="newBranchBtn">新建分支</button>' +
      "</div>" +
      '<div class="br-note">点其他分支可切换，点「合并」把该分支合入当前分支；新分支从当前最新版本创建，创建后仍停留在「' + esc(current) + "」。</div>";
  }

  function openBranchDialog() {
    if (!state.status || state.status.session) return;
    openModal({
      title: "分支",
      bodyHtml: branchDialogHtml(),
      hideOk: true,
      cancelLabel: "关闭",
      onOpen: function () {
        var input = $("newBranchName");
        if (input) input.focus();
      }
    });
  }

  function askSwitchBranch(name) {
    var current = (state.status && state.status.branch) || "";
    var body =
      "<div>把文档切换为「<b>" + esc(name) + "</b>」的最新内容，并停在「" + esc(name) + "」分支上。</div>" +
      '<div class="modal-note">当前稿会先自动保存并提交到「' + esc(current) + "」，不会丢失。</div>" +
      '<div class="modal-note">切换写回磁盘后，Word 里显示的仍是切换前的内容：请立即关闭本文档（不要保存）再重新打开。</div>';
    openModal({
      title: "切换分支",
      bodyHtml: body,
      okLabel: "切换",
      okClass: "primary",
      onOk: function () { switchBranch(name); }
    });
  }

  async function switchBranch(name) {
    closeModal();
    setBusy(true);
    clearBanner();
    try {
      await saveOrExplain();
      var dialog = (state.status && state.status.view && state.status.view.switchDialog) || {};
      var prepared = await api("branch/switch", {
        document: state.path, name: name, message: dialog.defaultMessage || "切换前保存当前稿", author: ""
      });
      var done = await api("plan/apply", { plan: prepared.plan });
      setBusy(false);
      await refresh({ quiet: true });
      var lead = (done && done.message) ? done.message + "\n\n" : "";
      setBanner("warn",
        lead + "Word 中显示的仍是切换前的内容：请立即关闭此文档（不要保存），再重新打开该文件，才能看到「" + name + "」的内容。",
        [{ label: "关闭文档", run: closeDocument }]);
    } catch (error) {
      setBusy(false);
      if (error && error.local) setBanner("error", errorText(error));
      else showError(error);
    }
  }

  async function createBranch() {
    if (state.busy) return;
    var input = $("newBranchName");
    var name = input ? String(input.value || "").trim() : "";
    if (!name) { shakeField(input); return; }
    setBusy(true);
    try {
      var result = await api("branch/create", { document: state.path, name: name });
      closeModal();
      toast(result.message || ("已创建分支「" + name + "」"));
      setBusy(false);
      await refresh({ quiet: true });
    } catch (error) {
      setBusy(false);
      showModalError(describeError(error));
    }
  }

  async function deleteBranch(name) {
    if (state.busy) return;
    setBusy(true);
    try {
      var deletable = await api("branch/deletable", { document: state.path });
      var item = (deletable.items || []).find(function (entry) { return entry.name === name; });
      setBusy(false);
      if (!item) {
        toast("分支「" + name + "」还有未合并的提交，不能删除");
        return;
      }
      openModal({
        title: "删除分支",
        bodyHtml: '<div class="confirm-text">' + esc(item.confirm) + "</div>",
        okLabel: "删除",
        okClass: "danger",
        onCancel: function () { openBranchDialog(); },
        onOk: function () { doDeleteBranch(name); }
      });
    } catch (error) {
      setBusy(false);
      showError(error);
    }
  }

  async function doDeleteBranch(name) {
    closeModal();
    setBusy(true);
    clearBanner();
    try {
      var result = await api("branch/delete", { document: state.path, name: name });
      toast(result.message || ("已删除分支「" + name + "」"));
      setBusy(false);
      await refresh({ quiet: true });
      openBranchDialog();
    } catch (error) {
      setBusy(false);
      showError(error);
    }
  }

  // ---- remote -------------------------------------------------------------------------------

  function canManageRemote() {
    return !!(state.status && !state.status.session && state.path);
  }

  function openLinkRemoteDialog() {
    if (!canManageRemote()) return;
    var remote = state.status.remote || {};
    var url = remote.url || "";
    var branch = remote.remote_branch || "main";
    var body =
      '<div class="field"><label for="remoteUrl">仓库地址</label>' +
        '<input id="remoteUrl" type="text" placeholder="https://github.com/你/仓库.git" value="' + esc(url) + '" spellcheck="false" autocomplete="off"></div>' +
      '<div class="field"><label for="remoteBranch">远程分支</label>' +
        '<input id="remoteBranch" type="text" placeholder="main" value="' + esc(branch) + '" spellcheck="false" autocomplete="off"></div>' +
      '<div class="br-note">支持 GitHub、Gitee 或自建 Git 服务的 HTTPS / SSH 地址，例如 git@github.com:你/仓库.git。' +
      "私有仓库需本机 Git 已配置好凭据（SSH Key 或钥匙串里的账号令牌）；首次关联会顺便获取远程并提示落后几个版本。</div>";
    openModal({
      title: url ? "更换关联仓库" : "关联远程仓库",
      bodyHtml: body,
      okLabel: "关联并获取",
      okClass: "primary",
      onOpen: function () {
        var input = $("remoteUrl");
        if (input) input.focus();
      },
      onOk: function () { linkRemote(); }
    });
  }

  async function linkRemote() {
    var urlInput = $("remoteUrl");
    var url = urlInput ? String(urlInput.value || "").trim() : "";
    var branchInput = $("remoteBranch");
    var branch = branchInput ? String(branchInput.value || "").trim() : "";
    if (!url) { shakeField(urlInput); return; }
    if (state.busy) return;
    closeModal();
    await runRemote("正在关联仓库并获取…", async function () {
      var result = await api("remote/link", { document: state.path, url: url, branch: branch || "main" });
      toast(result.message || "已关联远程仓库");
    });
  }

  async function runRemote(label, action) {
    setBusy(true);
    clearBanner();
    setRemoteBusyLabel(label);
    try {
      await action();
      setBusy(false);
      await refresh({ quiet: true });
    } catch (error) {
      setBusy(false);
      if (state.status) renderRemote(state.status);
      showError(error);
    }
  }

  function fetchRemote() {
    if (state.busy || !canManageRemote()) return;
    runRemote("正在获取远程信息…", async function () {
      var result = await api("remote/fetch", { document: state.path });
      toast(result.message || "已获取远程信息");
    });
  }

  function pushRemote() {
    if (state.busy || !canManageRemote()) return;
    runRemote("正在推送到远程…", async function () {
      var result = await api("remote/push", { document: state.path });
      toast(result.message || "已推送到远程");
    });
  }

  async function pullRemote() {
    if (state.busy || !canManageRemote()) return;
    setBusy(true);
    clearBanner();
    setRemoteBusyLabel("正在拉取远程更新…");
    try {
      await saveOrExplain();
      var result = await api("remote/pull", { document: state.path });
      if (result.action === "replace") {
        var done = await api("plan/apply", { plan: result.plan });
        setBusy(false);
        await refresh({ quiet: true });
        var lead = (done && done.message) ? done.message + "\n\n" : "";
        setBanner("warn",
          lead + "远程的新版本已写入磁盘。Word 中显示的仍是拉取前的内容：请立即关闭此文档（不要保存），再重新打开该文件，才能看到最新版本。",
          [{ label: "关闭文档", run: closeDocument }]);
        return;
      }
      setBusy(false);
      await refresh({ quiet: true });
      if (result.action === "merge") {
        await startMergeFlow(result.source);
        return;
      }
      if (result.action === "commitFirst") {
        setBanner("warn", result.message || "当前稿还有未提交的修改，请先提交后再拉取。");
      } else {
        toast(result.message || "已是最新，没有需要拉取的内容");
      }
    } catch (error) {
      setBusy(false);
      if (state.status) renderRemote(state.status);
      if (error && error.local) setBanner("error", errorText(error));
      else showError(error);
    }
  }

  // ---- review import & merge ----------------------------------------------------------------

  function localHistory() {
    return (state.status && state.status.history) || [];
  }

  function importDialogHtml() {
    var status = state.status || {};
    var head = status.head || "";
    var options = localHistory().map(function (revision) {
      var selected = revision.id === head ? " selected" : "";
      var label = (revision.shortId || String(revision.id || "").slice(0, 8)) + " · " + (revision.subject || "(无说明)") + " · " + (revision.dateText || "");
      return '<option value="' + esc(revision.id) + '"' + selected + ">" + esc(label) + "</option>";
    }).join("");
    var current = status.branch || "";
    return '<div class="field"><label for="reviewFile">返稿文件（.docx）</label>' +
        '<div class="file-row">' +
          '<input id="reviewFile" type="text" placeholder="/Users/你/Downloads/导师返稿.docx" spellcheck="false" autocomplete="off">' +
          '<button type="button" class="mini" id="pickReviewFileBtn">选择文件…</button>' +
        "</div></div>" +
      '<div class="field"><label for="reviewBasis">发给审阅人的版本（返稿基于哪一版改的）</label>' +
        '<select id="reviewBasis">' + options + "</select></div>" +
      '<div class="field"><label for="reviewer">审阅人</label>' +
        '<input id="reviewer" type="text" placeholder="例如：王老师（留空记为「审阅人」）" autocomplete="off"></div>' +
      '<div class="br-note">导入会先把返稿存为一个审阅归档（提交历史里可见），再合并到当前分支「' + esc(current) + "」。若当前稿有未提交的修改，会先自动提交一份「导入返稿前保存当前稿」。</div>";
  }

  function openImportDialog() {
    if (state.busy || !canManageRemote()) return;
    var status = state.status || {};
    if (!status.head) {
      toast("请先提交一个版本（把发给审阅人的那一版记下来），再导入返稿");
      return;
    }
    openModal({
      title: "导入返稿",
      bodyHtml: importDialogHtml(),
      okLabel: "导入并合并",
      okClass: "primary",
      onOpen: function () { var input = $("reviewFile"); if (input) input.focus(); },
      onOk: function () { doImportReview(); }
    });
  }

  function openMergeBranchDialog() {
    if (state.busy || !canManageRemote()) return;
    var current = (state.status && state.status.branch) || "";
    var others = localBranches().filter(function (name) { return name !== current; });
    var rows = others.map(function (name) {
      return '<div class="br-row">' +
        '<span class="br-pick"><span class="br-name">' + esc(name) + "</span></span>" +
        '<button type="button" class="mini accent" data-branch-merge="' + esc(name) + '">合并到当前</button>' +
      "</div>";
    }).join("");
    var body = '<div class="br-list">' + (rows || '<div class="br-empty">没有其他分支可以合并。先在「分支」里新建一个分支并在上面提交修改，再回来合并。</div>') + "</div>" +
      '<div class="br-note">把所选分支的最新内容合入当前分支「' + esc(current) + '」。合并前请先提交当前稿的改动；若两边分叉后都有修改，会让你选择以哪边为准。</div>';
    openModal({ title: "合并分支", bodyHtml: body, hideOk: true, cancelLabel: "关闭" });
  }

  async function pickReviewFile() {
    var picker = els.reviewFilePicker;
    var file = picker && picker.files && picker.files[0];
    if (picker) picker.value = "";
    if (!file) return;
    var error = $("modalError");
    if (error) error.classList.add("hidden");
    if (!/\.docx$/i.test(file.name)) {
      showModalError("只支持 .docx 格式的返稿文件。");
      return;
    }
    if (file.size > 96 * 1024 * 1024) {
      showModalError("返稿文件太大（超过 96 MB）。");
      return;
    }
    try {
      var buffer = await file.arrayBuffer();
      var result = await api("review/upload", { name: file.name, data: bufferToBase64(buffer) });
      var field = $("reviewFile");
      if (field) { field.value = result.file; field.classList.remove("shake"); }
      toast("已选择返稿：" + file.name);
    } catch (failure) {
      showModalError(describeError(failure));
    }
  }

  async function doImportReview() {
    if (state.busy) return;
    var fileInput = $("reviewFile");
    var file = fileInput ? String(fileInput.value || "").trim() : "";
    if (!file) { shakeField(fileInput); return; }
    var basisInput = $("reviewBasis");
    var basis = basisInput ? String(basisInput.value || "") : ((state.status && state.status.head) || "");
    if (!basis) { showModalError("缺少基准版本：请刷新后重新打开本窗口。"); return; }
    var reviewerInput = $("reviewer");
    var reviewer = reviewerInput ? String(reviewerInput.value || "").trim() : "";
    var before = { branch: (state.status && state.status.branch) || "", head: (state.status && state.status.head) || "" };
    closeModal();
    setBusy(true);
    clearBanner();
    setRemoteBusyLabel("正在归档并合并返稿…");
    try {
      await saveOrExplain();
      var current = await api("status", { document: state.path });
      if (!current.head || current.branch !== before.branch || current.head !== before.head) {
        throw new Error("分支或版本在操作期间发生了变化，请点右上角刷新后重新导入。");
      }
      var head = current.head;
      if (current.workingState !== "clean") {
        var committed = await api("commit", {
          document: state.path, message: "导入返稿前保存当前稿", author: "",
          expectedHead: head, expectedBranch: current.branch
        });
        head = committed.commit || head;
      }
      var body = { document: state.path, file: file, basis: basis, archiveOnly: true, expectedHead: head, expectedBranch: current.branch };
      if (reviewer) body.reviewer = reviewer;
      var imported = await api("review/import", body);
      setBusy(false);
      toast(imported.message || "返稿已归档");
      await refresh({ quiet: true });
      await startMergeFlow(imported.source, { summary: imported.message || "" });
    } catch (failure) {
      setBusy(false);
      if (state.status) renderRemote(state.status);
      if (failure && failure.local) setBanner("error", errorText(failure));
      else showError(failure);
    }
  }

  // 拉取分叉、分支合并、返稿合并共用：向内核要三份文件，再让用户确认合并结果。
  async function startMergeFlow(source, options) {
    if (!source || state.busy || !state.path) return;
    setBusy(true);
    clearBanner();
    setRemoteBusyLabel("正在准备合并…");
    try {
      var ctx = await api("merge/context", { document: state.path, source: source });
      setBusy(false);
      if (ctx.upToDate) {
        toast(ctx.message || "该分支已经合入当前分支，无需再合并");
        await refresh({ quiet: true });
        return;
      }
      if (state.status) renderRemote(state.status);
      openMergeDialog(ctx, options || {});
    } catch (failure) {
      setBusy(false);
      if (state.status) renderRemote(state.status);
      showError(failure);
    }
  }

  function mergeSourceLabel(ctx) {
    var source = String((ctx && ctx.sourceBranch) || "");
    if (isReviewSource(source)) return "返稿";
    if (source.indexOf("refs/remotes/") === 0) return "远程更新";
    return "分支「" + source + "」";
  }

  function readMergeMessage() {
    var input = $("mergeMessage");
    var value = input ? String(input.value || "").trim() : "";
    if (!value) { shakeField(input); return ""; }
    return value;
  }

  function focusMergeMessage() {
    var input = $("mergeMessage");
    if (input) { input.focus(); input.select && input.select(); }
  }

  function openMergeDialog(ctx, options) {
    var target = ctx.targetBranch || ((state.status && state.status.branch) || "");
    var source = String(ctx.sourceBranch || "");
    var review = isReviewSource(source);
    var label = mergeSourceLabel(ctx);
    var defaultMessage = review ? "合并返稿" : ("合并 " + label + " 到 " + target);
    var summary = options && options.summary ? '<div class="merge-summary">' + esc(options.summary) + "</div>" : "";
    var messageField = '<div class="field merge-message"><label for="mergeMessage">合并说明</label>' +
      '<input id="mergeMessage" type="text" value="' + esc(defaultMessage) + '" spellcheck="false" autocomplete="off"></div>';
    var closeNote = '<div class="modal-note">合并结果会写回磁盘并记成一次新提交。写回后 Word 里显示的仍是合并前的内容：请立即关闭本文档（不要保存）再重新打开。</div>';
    var title = "合并到「" + target + "」";
    if (ctx.basisIsTarget) {
      var lead = review
        ? "返稿要合入当前分支 <b>" + esc(target) + "</b>。"
        : "「" + esc(label) + "」有新的内容要合入当前分支 <b>" + esc(target) + "</b>。";
      var body = summary + "<div>" + lead + "</div>" +
        '<div class="modal-note">分叉之后「' + esc(target) + '」没有新提交，合并结果就是' + esc(label) + "的最新内容，可以直接采用。</div>" +
        (review ? '<div class="modal-note">返稿里的修订标记和批注会原样保留：重新打开文档后可在 Word「审阅」里逐条接受或拒绝，再保存并提交。</div>' : "") +
        messageField + closeNote;
      openModal({
        title: title,
        bodyHtml: body,
        okLabel: "合并并写回",
        okClass: "primary",
        onOpen: focusMergeMessage,
        onOk: function () {
          var message = readMergeMessage();
          if (!message) return;
          applyMerge(ctx, "incoming", message);
        }
      });
      return;
    }
    var both = summary +
      "<div>分叉之后，「<b>" + esc(target) + "</b>」和" + esc(label) + "都有修改。</div>" +
      '<div class="merge-warn">Word for Mac 没有「比较文档」接口，无法像 WPS / Windows 版那样自动生成带修订的逐段合并稿。请选择这份合并结果以哪边为准：</div>' +
      messageField +
      '<div class="merge-choices">' +
        '<button type="button" class="merge-choice" data-merge-side="incoming">' +
          '<span class="merge-choice-title">采用' + esc(label) + "的内容</span>" +
          '<span class="merge-choice-text">整份使用' + esc(label) + "；「" + esc(target) + "」分叉后的改动不进入新版本（仍可在提交历史里找回）。</span>" +
        "</button>" +
        '<button type="button" class="merge-choice" data-merge-side="target">' +
          '<span class="merge-choice-title">保留「' + esc(target) + "」当前内容</span>" +
          '<span class="merge-choice-text">不改文档，只把这次合并记入历史（之后可删除来源分支）。想手动挑选两边改动，可先「预览」来源内容再自行粘贴。</span>' +
        "</button>" +
      "</div>" +
      '<div class="modal-note">要逐段保留两边改动：先选「保留当前稿」合并，再点「导出」把' + esc(label) + "导出成 docx，把需要的段落复制进当前稿后提交。</div>" +
      closeNote;
    openModal({ title: title, bodyHtml: both, hideOk: true, cancelLabel: "取消" });
    state.mergeCtx = ctx;
  }

  // side = "incoming"（采用来源整份内容）或 "target"（保留当前分支内容）
  async function applyMerge(ctx, side, message) {
    closeModal();
    setBusy(true);
    clearBanner();
    setRemoteBusyLabel("正在合并并写回…");
    var plan = null;
    try {
      var draft = side === "incoming" ? ctx.incoming : ctx.target;
      if (!draft) throw new Error("内核没有返回可用的合并文件，请重试。");
      var review = ctx.review || {};
      await api("merge/register", {
        draft: draft,
        review: {
          original: review.original || state.path,
          head: review.head,
          branch: review.branch,
          sourceBranch: review.sourceBranch || ctx.sourceBranch || null,
          sourceTip: review.sourceTip || null,
          applyToOriginal: false,
          recordOnlyMerge: false
        }
      });
      var prepared = await api("merge/finish", { draft: draft, message: message, author: "" });
      plan = prepared.plan;
      var done = await api("plan/apply", { plan: plan });
      plan = null;
      setBusy(false);
      await refresh({ quiet: true });
      var lead = (done && done.message) ? done.message + "\n\n" : "";
      setBanner("warn",
        lead + "合并结果已写入磁盘。Word 中显示的仍是合并前的内容：请立即关闭此文档（不要保存），再重新打开该文件，才能看到合并后的版本。",
        [{ label: "关闭文档", run: closeDocument }]);
    } catch (failure) {
      if (plan) { try { await api("plan/cancel", { plan: plan }); } catch (e) { /* 释放文档锁，忽略清理失败 */ } }
      setBusy(false);
      if (state.status) renderRemote(state.status);
      if (failure && failure.local) setBanner("error", errorText(failure));
      else showError(failure);
    }
  }

  // ---- wiring -------------------------------------------------------------------------------

  function bindEvents() {
    els.refreshBtn.addEventListener("click", function () { refresh(); });
    els.commitBtn.addEventListener("click", commit);
    els.message.addEventListener("keydown", function (event) {
      if ((event.metaKey || event.ctrlKey) && event.key === "Enter") {
        event.preventDefault();
        commit();
      }
    });
    els.message.addEventListener("input", function () {
      els.message.placeholder = "这次改了什么？（例如：补充第二章案例）";
    });

    els.graph.addEventListener("click", function (event) {
      var button = event.target.closest ? event.target.closest("button[data-act]") : null;
      if (!button) return;
      var revision = revisionAt(Number(button.getAttribute("data-index")));
      if (!revision) return;
      var action = button.getAttribute("data-act");
      if (action === "preview") previewRevision(revision);
      else if (action === "export") exportRevision(revision);
      else if (action === "restore") askRestore(revision);
    });

    els.branchBtn.addEventListener("click", openBranchDialog);

    els.remoteLinkBtn.addEventListener("click", openLinkRemoteDialog);
    els.remoteEditBtn.addEventListener("click", openLinkRemoteDialog);
    els.remoteFetchBtn.addEventListener("click", fetchRemote);
    els.remotePullBtn.addEventListener("click", pullRemote);
    els.remotePushBtn.addEventListener("click", pushRemote);

    els.importReviewBtn.addEventListener("click", openImportDialog);
    els.mergeBranchBtn.addEventListener("click", openMergeBranchDialog);
    if (els.reviewFilePicker) els.reviewFilePicker.addEventListener("change", pickReviewFile);

    $("modalBody").addEventListener("click", function (event) {
      var target = event.target;
      if (!target || !target.closest) return;
      var pick = target.closest("[data-branch-pick]");
      if (pick) {
        var name = pick.getAttribute("data-branch-pick");
        if (name && name !== (state.status && state.status.branch)) askSwitchBranch(name);
        return;
      }
      var mergeBranch = target.closest("[data-branch-merge]");
      if (mergeBranch) {
        var mergeName = mergeBranch.getAttribute("data-branch-merge");
        if (mergeName) { closeModal(); startMergeFlow(mergeName); }
        return;
      }
      var sideButton = target.closest("[data-merge-side]");
      if (sideButton) {
        var side = sideButton.getAttribute("data-merge-side");
        var pending = state.mergeCtx;
        if (!pending || !side) return;
        var message = readMergeMessage();
        if (!message) return;
        applyMerge(pending, side, message);
        return;
      }
      var del = target.closest("[data-branch-del]");
      if (del) {
        var doomed = del.getAttribute("data-branch-del");
        if (doomed) deleteBranch(doomed);
        return;
      }
      if (target.closest("#newBranchBtn")) createBranch();
      if (target.closest("#pickReviewFileBtn")) {
        var picker = els.reviewFilePicker;
        if (picker && typeof picker.click === "function") picker.click();
        return;
      }
    });
    $("modalBody").addEventListener("keydown", function (event) {
      if (event.key === "Enter" && event.target && event.target.id === "newBranchName") {
        event.preventDefault();
        createBranch();
      }
    });

    $("modalCancel").addEventListener("click", function () {
      var run = state.modalCancel;
      if (run) run();
      else closeModal();
    });
    $("modalOk").addEventListener("click", function () {
      var run = state.modalOk;
      if (run) run();
    });
    $("modal").addEventListener("click", function (event) {
      if (event.target === $("modal")) closeModal();
    });
    document.addEventListener("keydown", function (event) {
      if (event.key === "Escape") closeModal();
      if (event.key === "r" && (event.metaKey || event.ctrlKey) && !event.shiftKey && event.target !== els.message) {
        event.preventDefault();
        refresh();
      }
    });

    window.addEventListener("focus", function () {
      if (state.path && !state.busy && documentPath() !== state.path) refresh({ quiet: true });
    });
  }

  // ================= 多视图与功能区 =================

  function parseQuery() {
    var params = {};
    var search = String(window.location.search || "");
    if (search.charAt(0) === "?") search = search.slice(1);
    if (!search) return params;
    search.split("&").forEach(function (pair) {
      if (!pair) return;
      var index = pair.indexOf("=");
      var key = index < 0 ? pair : pair.slice(0, index);
      var value = index < 0 ? "" : pair.slice(index + 1);
      try {
        params[decodeURIComponent(key.replace(/\+/g, " "))] = decodeURIComponent(value.replace(/\+/g, " "));
      } catch (e) { /* ignore malformed query */ }
    });
    return params;
  }

  function detectCapabilities() {
    var req = window.Office && Office.context && Office.context.requirements;
    function has(version) {
      try { return !!(req && typeof req.isSetSupported === "function" && req.isSetSupported("WordApi", version)); } catch (e) { return false; }
    }
    state.capabilities = {
      comments: has("1.4"),
      revisions: has("1.6"),
      openDocument: has("1.6")
    };
  }

  function setView(view, options) {
    options = options || {};
    var allowed = ["graph", "project", "overview", "review", "settings"];
    if (allowed.indexOf(view) < 0) view = "graph";
    state.view = view;
    var buttons = document.querySelectorAll(".nav-btn");
    for (var i = 0; i < buttons.length; i++) {
      var isActive = buttons[i].getAttribute("data-view") === view;
      buttons[i].classList.toggle("active", isActive);
      buttons[i].setAttribute("aria-selected", isActive ? "true" : "false");
    }
    var views = { graph: "viewGraph", project: "viewProject", overview: "viewOverview", review: "viewReview", settings: "viewSettings" };
    Object.keys(views).forEach(function (name) {
      var el = $(views[name]);
      if (el) el.classList.toggle("hidden", name !== view);
    });
    if (view === "project") initProjectView();
    if (view === "overview") refreshOverview();
    if (view === "review") refreshReview(false);
    if (view === "settings") loadSettings();
  }

  function flushPendingAction() {
    var action = state.pendingAction;
    if (!action) return;
    state.pendingAction = "";
    runRibbonAction(action);
  }

  function runRibbonAction(action) {
    if (action === "import-review") {
      if (!state.path || !state.status) { toast("请先打开并保存一份 .docx 文档，再导入返稿"); return; }
      openImportDialog();
    } else if (action === "merge-branch") {
      if (!state.path || !state.status) { toast("请先打开并保存一份 .docx 文档"); return; }
      openMergeBranchDialog();
    } else if (action === "compare") {
      if (!state.path || !state.status) { toast("请先打开并保存一份 .docx 文档"); return; }
      openDiffSummary(null);
    } else if (action === "fetch") {
      if (!state.path || !state.status) { toast("请先打开并保存一份 .docx 文档"); return; }
      fetchRemote();
    } else if (action === "pull") {
      if (!state.path || !state.status) { toast("请先打开并保存一份 .docx 文档"); return; }
      pullRemote();
    } else if (action === "push") {
      if (!state.path || !state.status) { toast("请先打开并保存一份 .docx 文档"); return; }
      pushRemote();
    } else if (action === "link-remote") {
      if (!state.path || !state.status) { toast("请先打开并保存一份 .docx 文档"); return; }
      openLinkRemoteDialog();
    } else if (action === "new-branch") {
      if (!state.path || !state.status) { toast("请先打开并保存一份 .docx 文档"); return; }
      openBranchDialog();
      setTimeout(function () { var input = $("newBranchName"); if (input) input.focus(); }, 30);
    } else if (action === "delete-branch" || action === "branch-dialog") {
      if (!state.path || !state.status) { toast("请先打开并保存一份 .docx 文档"); return; }
      openBranchDialog();
    } else if (action === "focus-commit") {
      if (!state.path || !state.status) { toast("请先打开并保存一份 .docx 文档"); return; }
      setView("graph");
      var msgInput = $("message");
      if (msgInput) {
        if (typeof msgInput.scrollIntoView === "function") {
          try { msgInput.scrollIntoView({ behavior: "smooth", block: "center" }); } catch (e) { msgInput.scrollIntoView(); }
        }
        setTimeout(function () { try { msgInput.focus(); } catch (e) {} }, 120);
      }
      toast("写一句提交说明，然后点「提交版本」");
    } else if (action === "focus-history") {
      setView("graph");
      var section = $("historySec");
      if (section && typeof section.scrollIntoView === "function") {
        try { section.scrollIntoView({ behavior: "smooth", block: "start" }); } catch (e) { section.scrollIntoView(); }
      }
      toast("请在提交历史里选择版本，再点「预览」「另存」或「恢复」");
    } else if (action === "clone") {
      setView("project");
      openCloneDialog();
    } else if (action === "clean-cache") {
      setView("settings");
      cleanCache();
    }
  }

  function installRibbonWatcher() {
    var last = "";
    function read() {
      try { return localStorage.getItem("wordgit.ribbonRequest") || ""; } catch (e) { return ""; }
    }
    last = read();
    if (typeof setInterval !== "function") return;
    setInterval(function () {
      var raw = read();
      if (!raw || raw === last) return;
      last = raw;
      var request = null;
      try { request = JSON.parse(raw); } catch (e) { return; }
      if (!request) return;
      if (request.at && Date.now() - Number(request.at) > 15000) return;
      if (request.view) setView(request.view);
      if (request.action) runRibbonAction(request.action);
    }, 700);
  }

  // ---- 最近打开 ----------------------------------------------------------------------------

  var RECENT_KEY = "wordgit.recentDocs.v1";

  function readRecent() {
    try {
      var raw = localStorage.getItem(RECENT_KEY);
      var parsed = raw ? JSON.parse(raw) : [];
      return Array.isArray(parsed) ? parsed.filter(function (item) { return item && typeof item.path === "string" && item.path; }) : [];
    } catch (e) { return []; }
  }

  function writeRecent(list) {
    try { localStorage.setItem(RECENT_KEY, JSON.stringify(list.slice(0, 15))); } catch (e) { /* ignore */ }
  }

  function rememberRecent(path) {
    if (!path || !isWordDocumentPath(path)) return;
    var list = readRecent().filter(function (item) { return item.path !== path; });
    list.unshift({ path: path, name: baseName(path), at: Date.now() });
    writeRecent(list);
    renderRecentDocs();
  }

  function renderRecentDocs() {
    var box = $("recentDocs");
    if (!box) return;
    var list = readRecent();
    var count = $("recentCount");
    if (count) count.textContent = list.length ? list.length + " 份" : "";
    if (!list.length) {
      box.innerHTML = '<div class="ws-empty" style="padding:10px">还没有最近打开记录。</div>';
      return;
    }
    box.innerHTML = list.map(function (item) {
      return '<div class="ws-recent-row" data-recent-open="' + esc(item.path) + '" title="' + esc(item.path) + '">' +
        '<span class="ws-icon">📄</span>' +
        '<span class="ws-name">' + esc(item.name || baseName(item.path)) + "</span>" +
        '<span class="ws-path">' + esc(dirName(item.path)) + "</span>" +
        '<button type="button" class="ws-open" data-recent-reveal="' + esc(item.path) + '">显示</button>' +
      "</div>";
    }).join("");
  }

  function dirName(path) {
    var index = String(path).lastIndexOf("/");
    return index > 0 ? String(path).slice(0, index) : "/";
  }

  function joinPath(dir, name) {
    if (!dir) return name;
    return String(dir).replace(/\/+$/, "") + "/" + String(name).replace(/^\/+/, "");
  }

  function projectAbsolutePath(root, path) {
    if (!path) return "";
    if (String(path).charAt(0) === "/") return String(path);
    return joinPath(root, path);
  }

  // ---- 在 Word 打开文档 ----------------------------------------------------------------------

  async function openWordDoc(path) {
    if (!path || state.busy) return;
    setBusy(true);
    clearBanner();
    try {
      if (!isWordDocumentPath(path)) {
        await api("workspace/open", { path: path });
        setBusy(false);
        toast("已交给系统默认应用打开");
        return;
      }
      if (!(window.Word && typeof Word.run === "function") || !state.capabilities.openDocument) {
        throw new Error("当前 Word 版本不支持从加载项直接打开文档（需要 WordApi 1.6）。请手动打开：" + path);
      }
      await Word.run(async function (context) {
        context.application.openDocument(path);
        await context.sync();
      });
      rememberRecent(path);
      setBusy(false);
      toast("已请求 Word 打开：" + baseName(path));
      setTimeout(function () { refresh({ quiet: true }); }, 900);
    } catch (error) {
      setBusy(false);
      showError(error);
    }
  }

  // ---- 项目侧栏 ----------------------------------------------------------------------------

  function initProjectView() {
    var input = $("projectFolderInput");
    if (!input) return;
    if (state.workspace.folder) input.value = state.workspace.folder;
    if (!input.value) {
      var saved = "";
      try { saved = localStorage.getItem("wordgit.lastFolder") || ""; } catch (e) { /* ignore */ }
      if (!saved && state.path) saved = dirName(state.path);
      if (saved) input.value = saved;
    }
    if (!state.workspace.folder && input.value.trim()) {
      loadWorkspace(input.value.trim());
    } else {
      renderProject();
    }
  }

  async function loadWorkspace(folder) {
    folder = String(folder || "").trim();
    if (!folder) { toast("请先选择或输入文件夹路径"); return; }
    var ws = state.workspace;
    ws.folder = folder;
    ws.children = {};
    ws.expanded = {};
    ws.selected = "";
    ws.project = null;
    ws.loading = true;
    try { localStorage.setItem("wordgit.lastFolder", folder); } catch (e) { /* ignore */ }
    renderProject();
    try {
      var result = await api("workspace/list", { folder: folder });
      if (ws.folder !== folder) return;
      ws.children[folder] = { entries: result.entries || [], total: result.total || 0, truncated: !!result.truncated };
      ws.project = result.project || null;
      ws.expanded[folder] = true;
      ws.loading = false;
      renderProject();
    } catch (error) {
      if (ws.folder !== folder) return;
      ws.loading = false;
      renderProject();
      showError(error);
    }
  }

  async function reloadWorkspace() {
    var ws = state.workspace;
    if (!ws.folder) return;
    var root = ws.folder;
    var expanded = Object.keys(ws.expanded || {});
    ws.children = {};
    ws.expanded = {};
    try {
      var result = await api("workspace/list", { folder: root });
      ws.children[root] = { entries: result.entries || [], total: result.total || 0, truncated: !!result.truncated };
      ws.project = result.project || null;
      ws.expanded[root] = true;
      expanded.sort(function (a, b) { return a.length - b.length; });
      for (var i = 0; i < expanded.length; i++) {
        var dir = expanded[i];
        if (dir === root) continue;
        try {
          var sub = await api("workspace/list", { folder: dir });
          ws.children[dir] = { entries: sub.entries || [], total: sub.total || 0, truncated: !!sub.truncated };
          ws.expanded[dir] = true;
        } catch (e) { /* 文件夹可能已被移动/删除 */ }
      }
    } catch (error) {
      showError(error);
    }
    renderProject();
  }

  async function toggleWorkspaceFolder(path) {
    var ws = state.workspace;
    if (ws.expanded[path]) {
      delete ws.expanded[path];
      renderProject();
      return;
    }
    ws.expanded[path] = true;
    if (!ws.children[path]) {
      ws.children[path] = { loading: true, entries: [] };
      renderProject();
      try {
        var result = await api("workspace/list", { folder: path });
        ws.children[path] = { entries: result.entries || [], total: result.total || 0, truncated: !!result.truncated };
      } catch (error) {
        delete ws.expanded[path];
        ws.children[path] = { error: true, entries: [] };
        toast("读取文件夹失败：" + errorText(error));
      }
    }
    renderProject();
  }

  function workspaceSelectedEntry() {
    var ws = state.workspace;
    if (!ws.selected) return null;
    var keys = Object.keys(ws.children || {});
    for (var i = 0; i < keys.length; i++) {
      var entries = (ws.children[keys[i]] && ws.children[keys[i]].entries) || [];
      for (var j = 0; j < entries.length; j++) {
        if (entries[j].path === ws.selected) return entries[j];
      }
    }
    return { path: ws.selected, name: baseName(ws.selected), directory: false };
  }

  function targetFolderForCreate() {
    var entry = workspaceSelectedEntry();
    if (entry && entry.directory) return entry.path;
    if (entry) return dirName(entry.path);
    return state.workspace.folder;
  }

  function entryBadges(entry) {
    var html = "";
    if (state.path && entry.path === state.path) html += '<span class="ws-badge current">当前</span>';
    var git = String(entry.gitState || "");
    if (git && git !== "clean") {
      var label = git === "changed" ? "已修改" : git === "untracked" ? "新文件" : git === "noCommit" ? "未提交" : git === "missing" ? "缺失" : git;
      var cls = (git === "missing" || git === "clean") ? "muted" : "dirty";
      html += '<span class="ws-badge ' + cls + '">' + esc(label) + "</span>";
    }
    if (entry.ahead) html += '<span class="ws-badge ahead">↑' + esc(entry.ahead) + "</span>";
    if (entry.behind) html += '<span class="ws-badge behind">↓' + esc(entry.behind) + "</span>";
    return html;
  }

  function renderWorkspaceEntries(folder, depth) {
    var data = state.workspace.children[folder];
    if (!data) return "";
    if (data.loading) return '<div class="ws-empty" style="padding-left:' + (12 + depth * 14) + 'px">正在读取…</div>';
    if (data.error) return '<div class="ws-empty" style="padding-left:' + (12 + depth * 14) + 'px">读取失败</div>';
    var entries = data.entries || [];
    if (!entries.length) return '<div class="ws-empty" style="padding-left:' + (12 + depth * 14) + 'px">空文件夹</div>';
    var html = entries.map(function (entry) {
      var isDir = !!entry.directory;
      var expanded = isDir && !!state.workspace.expanded[entry.path];
      var selected = state.workspace.selected === entry.path;
      var docx = !isDir && isWordDocumentPath(entry.path);
      var caret = isDir ? (expanded ? "▾" : "▸") : "";
      var icon = isDir ? (expanded ? "📂" : "📁") : (docx ? "📄" : "📎");
      var row = '<div class="ws-item' + (selected ? " selected" : "") + (entry.path === state.path ? " current" : "") + '" data-path="' + esc(entry.path) + '" data-dir="' + (isDir ? "1" : "0") + '" style="padding-left:' + (6 + depth * 14) + 'px" role="treeitem">' +
        '<span class="ws-caret">' + caret + "</span>" +
        '<span class="ws-icon">' + icon + "</span>" +
        '<span class="ws-name" title="' + esc(entry.path) + '">' + esc(entry.name) + "</span>" +
        (isDir ? "" : entryBadges(entry)) +
        (docx ? '<button type="button" class="ws-open" data-ws-open="' + esc(entry.path) + '">打开</button>' : "") +
      "</div>";
      if (isDir && expanded) row += renderWorkspaceEntries(entry.path, depth + 1);
      return row;
    }).join("");
    if (data.truncated) html += '<div class="ws-empty">文件夹内容较多，仅显示前一部分。</div>';
    return html;
  }

  function renderProject() {
    var ws = state.workspace;
    var tree = $("workspaceTree");
    if (!tree) return;
    var info = $("projectInfo");
    var rootData = ws.folder ? ws.children[ws.folder] : null;
    $("workspaceCount").textContent = ws.folder ? ((rootData && rootData.entries ? rootData.entries.length : 0) + " 项") : "";
    $("projectMakeBtn").classList.toggle("hidden", !!ws.project || !ws.folder);
    $("projectRevealBtn").classList.toggle("hidden", !ws.folder);
    var linked = !!(ws.project && ws.project.url);
    info.classList.toggle("linked", linked);
    if (!ws.folder) {
      info.textContent = "选择或输入一个文件夹路径来浏览文档";
    } else if (ws.project) {
      var view = ws.project.view || {};
      var label = view.label || view.title || view.subtitle || "";
      info.textContent = "项目已关联" + (label ? " · " + label : "") + (ws.project.url ? "\n远程：" + ws.project.url : "") + (ws.project.missingCount ? "\n缺失文档：" + ws.project.missingCount : "");
      info.style.whiteSpace = "pre-wrap";
    } else {
      info.style.whiteSpace = "normal";
      info.textContent = "当前文件夹尚未设为 WordGit 项目。点「设为项目」可统一管理文件夹里的多份文档、分支和远程仓库。";
    }
    if (!ws.folder) {
      tree.innerHTML = '<div class="ws-empty">还没有选择文件夹。点上方「选择…」或在输入框里填写路径后点「打开」。</div>';
    } else if (ws.loading) {
      tree.innerHTML = '<div class="ws-empty">正在读取文件夹…</div>';
    } else {
      tree.innerHTML = renderWorkspaceEntries(ws.folder, 0);
    }
    var selected = workspaceSelectedEntry();
    $("wsRenameBtn").disabled = !selected;
    $("wsDuplicateBtn").disabled = !selected || !!selected.directory;
    $("wsTrashBtn").disabled = !selected;
    renderRecentDocs();
  }

  function openTextInputModal(options) {
    openModal({
      title: options.title,
      bodyHtml: options.bodyHtml,
      okLabel: options.okLabel || "确定",
      onOpen: function () {
        var input = $("modalTextInput");
        if (input) { input.focus(); if (input.select) input.select(); }
      },
      onOk: options.onOk
    });
  }

  function chooseFolderDialog() {
    return openModal({
      title: "选择文件夹",
      bodyHtml: '<div>请输入或粘贴文件夹的绝对路径：</div><input id="modalTextInput" class="modal-input" type="text" placeholder="/Users/你/Documents/论文项目" spellcheck="false" autocomplete="off">',
      okLabel: "打开",
      onOpen: function () { var input = $("modalTextInput"); if (input) input.focus(); },
      onOk: function () {
        var value = ($("modalTextInput").value || "").trim();
        if (!value) { showModalError("请输入文件夹路径"); return; }
        closeModal();
        var input = $("projectFolderInput");
        if (input) input.value = value;
        loadWorkspace(value);
      }
    });
  }

  async function pickFolderPath() {
    try {
      var result = await api("workspace/choose", { kind: "folder" });
      if (result && result.cancelled) return null;
      if (result && result.path) return result.path;
    } catch (error) {
      toast("无法打开系统选择窗口：" + errorText(error));
    }
    return null;
  }

  async function chooseProjectFolder() {
    if (state.busy) return;
    var chosen = await pickFolderPath();
    if (!chosen) return;
    var input = $("projectFolderInput");
    if (input) input.value = chosen;
    loadWorkspace(chosen);
  }

  function openFolderFromInput() {
    var input = $("projectFolderInput");
    var value = input ? input.value.trim() : "";
    if (!value) { chooseFolderDialog(); return; }
    loadWorkspace(value);
  }

  function askNewDocument() {
    var folder = targetFolderForCreate();
    if (!folder) { toast("请先选择项目文件夹"); return; }
    openTextInputModal({
      title: "新建文档",
      bodyHtml: '<div>在 <b>' + esc(baseName(folder)) + "</b> 下新建 Word 文档：</div>" +
        '<input id="modalTextInput" class="modal-input" type="text" placeholder="例如：第三章初稿.docx" spellcheck="false" autocomplete="off">',
      okLabel: "创建",
      onOk: async function () {
        var name = ($("modalTextInput").value || "").trim();
        if (!name) { showModalError("请输入文件名"); return; }
        if (!/\.docx$/i.test(name)) name += ".docx";
        closeModal();
        setBusy(true);
        try {
          var result = await api("workspace/create-doc", { folder: folder, name: name });
          toast("已创建：" + baseName(result.path || name));
          setBusy(false);
          await reloadWorkspace();
        } catch (error) { setBusy(false); showError(error); }
      }
    });
  }

  function askNewFolder() {
    var folder = targetFolderForCreate();
    if (!folder) { toast("请先选择项目文件夹"); return; }
    openTextInputModal({
      title: "新建文件夹",
      bodyHtml: '<div>在 <b>' + esc(baseName(folder)) + "</b> 下新建子文件夹：</div>" +
        '<input id="modalTextInput" class="modal-input" type="text" placeholder="例如：初稿存档" spellcheck="false" autocomplete="off">',
      okLabel: "创建",
      onOk: async function () {
        var name = ($("modalTextInput").value || "").trim();
        if (!name) { showModalError("请输入文件夹名称"); return; }
        closeModal();
        setBusy(true);
        try {
          var result = await api("workspace/create-folder", { folder: folder, name: name });
          toast("已创建文件夹：" + baseName(result.path || name));
          setBusy(false);
          await reloadWorkspace();
        } catch (error) { setBusy(false); showError(error); }
      }
    });
  }

  function askRenameSelected() {
    var entry = workspaceSelectedEntry();
    if (!entry) return;
    openTextInputModal({
      title: "重命名",
      bodyHtml: '<div>重命名 <b>' + esc(entry.name) + "</b>：</div>" +
        '<input id="modalTextInput" class="modal-input" type="text" value="' + esc(entry.name) + '" spellcheck="false" autocomplete="off">',
      okLabel: "重命名",
      onOk: async function () {
        var name = ($("modalTextInput").value || "").trim();
        if (!name) { showModalError("请输入新名称"); return; }
        if (name === entry.name) { closeModal(); return; }
        if (!entry.directory && isWordDocumentPath(entry.path) && !/\.docx$/i.test(name)) name += ".docx";
        closeModal();
        setBusy(true);
        try {
          await api("workspace/rename", { path: entry.path, newName: name });
          state.workspace.selected = "";
          toast("已重命名");
          setBusy(false);
          await reloadWorkspace();
        } catch (error) { setBusy(false); showError(error); }
      }
    });
  }

  async function duplicateSelected() {
    var entry = workspaceSelectedEntry();
    if (!entry || entry.directory || state.busy) return;
    setBusy(true);
    try {
      await api("workspace/duplicate", { path: entry.path });
      toast("已创建副本");
      setBusy(false);
      await reloadWorkspace();
    } catch (error) { setBusy(false); showError(error); }
  }

  function askTrashSelected() {
    var entry = workspaceSelectedEntry();
    if (!entry) return;
    openModal({
      title: "移到废纸篓",
      bodyHtml: '<div>将把 <b>' + esc(entry.name) + "</b> 移到系统废纸篓，之后可从废纸篓恢复。</div>" +
        '<div class="modal-note">只移动这个文件/文件夹，不会删除它的 WordGit 历史记录。</div>',
      okLabel: "移到废纸篓",
      okClass: "danger",
      onOk: async function () {
        closeModal();
        setBusy(true);
        try {
          await api("workspace/trash", { path: entry.path });
          state.workspace.selected = "";
          toast("已移到废纸篓");
          setBusy(false);
          await reloadWorkspace();
        } catch (error) { setBusy(false); showError(error); }
      }
    });
  }

  function askMakeProject() {
    var folder = state.workspace.folder;
    if (!folder) return;
    openModal({
      title: "设为 WordGit 项目",
      bodyHtml: '<div>把 <b>' + esc(baseName(folder)) + "</b> 设为一个 WordGit 项目？</div>" +
        '<div class="modal-note">项目内的所有 .docx 文档会共享分支、远程仓库和统一提交记录；现有单文档历史不会丢失。</div>',
      okLabel: "设为项目",
      onOk: async function () {
        closeModal();
        setBusy(true);
        try {
          var result = await api("project/create", { folder: folder });
          toast((result && result.message) || "已设为项目");
          setBusy(false);
          await reloadWorkspace();
          if (state.path) refresh({ quiet: true });
        } catch (error) { setBusy(false); showError(error); }
      }
    });
  }

  function openCloneDialog() {
    openModal({
      title: "克隆仓库",
      bodyHtml: '<div>从远程 Git 仓库克隆一个 WordGit 项目文件夹：</div>' +
        '<label class="field-label" style="margin-top:8px">仓库地址</label>' +
        '<input id="cloneUrlInput" class="modal-input" type="text" placeholder="https://github.com/你/论文项目.git" spellcheck="false" autocomplete="off">' +
        '<label class="field-label" style="margin-top:8px">克隆到文件夹</label>' +
        '<div class="folder-row">' +
          '<input id="cloneTargetInput" class="modal-input" type="text" placeholder="/Users/你/Documents/论文副本" spellcheck="false" autocomplete="off">' +
          '<button type="button" class="mini" id="clonePickBtn">选择…</button>' +
        "</div>" +
        '<div class="br-note">目标文件夹需不存在或为空；克隆完成后会切换到该文件夹。</div>',
      okLabel: "克隆",
      onOpen: function () {
        var pick = $("clonePickBtn");
        if (pick) {
          pick.addEventListener("click", async function () {
            var chosen = await pickFolderPath();
            if (chosen) { var target = $("cloneTargetInput"); if (target) target.value = chosen; }
          });
        }
      },
      onOk: async function () {
        var url = ($("cloneUrlInput").value || "").trim();
        var target = ($("cloneTargetInput").value || "").trim();
        if (!url) { showModalError("请输入远程仓库地址"); return; }
        if (!target) { showModalError("请选择或输入克隆目标文件夹"); return; }
        closeModal();
        setBusy(true);
        setBanner("info", "正在克隆仓库…");
        try {
          var result = await api("project/clone", { url: url, folder: target, branch: "" });
          clearBanner();
          toast((result && result.message) || "克隆完成");
          setBusy(false);
          var folder = (result && result.project && result.project.root) || target;
          var input = $("projectFolderInput");
          if (input) input.value = folder;
          await loadWorkspace(folder);
        } catch (error) { clearBanner(); setBusy(false); showError(error); }
      }
    });
  }

  // ---- 项目概览 ----------------------------------------------------------------------------

  async function refreshOverview() {
    var root = $("overviewBody");
    if (!root) return;
    if (!state.path) {
      root.innerHTML = '<section class="card"><div class="ws-empty">还没有打开文档。请先打开并保存一份 .docx 文档，再查看项目概览。</div></section>' +
        '<section class="card"><div class="overview-title">想从远程开始？</div><div class="overview-sub">可以克隆一个 WordGit 项目仓库到本地，再打开其中的文档。</div><div class="overview-actions"><button class="mini accent" id="overviewCloneBtn" type="button">克隆仓库…</button></div></section>';
      var cloneBtn = $("overviewCloneBtn");
      if (cloneBtn) cloneBtn.addEventListener("click", openCloneDialog);
      return;
    }
    root.innerHTML = '<section class="card"><div class="ws-empty">正在读取项目信息…</div></section>';
    try {
      var status = state.status || await api("status", { document: state.path });
      state.status = status;
      if (!status.project) {
        root.innerHTML = '<section class="card"><div class="overview-title">' + esc(baseName(state.path)) + '</div><div class="overview-sub">这份文档当前按单文档管理，还没有加入项目。</div>' +
          '<div class="overview-actions"><button class="mini accent" id="overviewMakeProjectBtn" type="button">把当前文件夹设为项目</button><button class="mini" id="overviewOpenProjectBtn" type="button">前往项目侧栏</button></div>' +
          '<div class="br-note">项目模式会让同一文件夹里的多份文档共享分支与远程仓库，并支持批量提交。</div></section>';
        var makeBtn = $("overviewMakeProjectBtn");
        if (makeBtn) makeBtn.addEventListener("click", async function () {
          var folder = dirName(state.path);
          setBusy(true);
          try {
            var res = await api("project/create", { folder: folder });
            toast((res && res.message) || "已设为项目");
            setBusy(false);
            await refresh({ quiet: true });
            refreshOverview();
          } catch (e) { setBusy(false); showError(e); }
        });
        var openBtn = $("overviewOpenProjectBtn");
        if (openBtn) openBtn.addEventListener("click", function () {
          var input = $("projectFolderInput");
          if (input) input.value = dirName(state.path);
          setView("project");
        });
        return;
      }
      var result = await api("project/status", { document: state.path });
      state.overview.data = result.project || null;
      state.overview.checked = {};
      ((state.overview.data && state.overview.data.untracked) || []).forEach(function (path) {
        state.overview.checked[path] = true;
      });
      renderOverview();
    } catch (error) {
      root.innerHTML = '<section class="card"><div class="ws-empty">读取项目信息失败：' + esc(errorText(error)) + "</div></section>";
    }
  }

  function overviewStateLabel(stateName) {
    return { clean: "已提交", changed: "已修改", noCommit: "未提交", missing: "缺失" }[stateName] || stateName || "";
  }

  function renderOverview() {
    var root = $("overviewBody");
    var data = state.overview.data;
    if (!root || !data) return;
    var view = data.view || {};
    var files = (data.files || []).slice();
    (data.untracked || []).forEach(function (path) {
      var exists = files.some(function (file) { return file.path === path; });
      if (!exists) files.push({ path: path, exists: true, workingState: "noCommit", branch: "", remote: {} });
    });
    var incoming = data.incoming || [];
    var remoteLinked = false;
    files.forEach(function (file) { if (file.remote && file.remote.linked) remoteLinked = true; });
    var title = view.title || baseName(data.root || "") || "项目概览";
    var subtitle = view.subtitle || data.root || "";
    var html = "";
    html += '<section class="card">' +
      '<div class="overview-title">' + esc(title) + "</div>" +
      '<div class="overview-sub">' + esc(subtitle) + "</div>" +
      (view.glance ? '<div class="diff-glance">' + esc(view.glance) + "</div>" : "") +
      '<div class="overview-actions">' +
        '<button class="mini accent" id="overviewRefreshBtn" type="button">刷新</button>' +
        '<button class="mini" id="overviewLinkBtn" type="button">' + (remoteLinked ? "更换远程…" : "关联仓库…") + "</button>" +
        '<button class="mini" id="overviewFetchBtn" type="button">获取全部</button>' +
        '<button class="mini accent" id="overviewPushBtn" type="button">推送全部</button>' +
        '<button class="mini" id="overviewCommitBtn" type="button">批量提交…</button>' +
      "</div>" +
      '<div class="br-note">' + esc(view.text || "勾选需要提交的已修改文档，可一次性生成项目提交；获取/推送作用于整个项目仓库。") + "</div>" +
    "</section>";

    if (incoming.length) {
      html += '<section class="card"><div class="incoming-box">' +
        '<div class="incoming-title">有待接收的新稿件（' + incoming.length + '）</div>' +
        incoming.map(function (item) {
          var iv = item.view || {};
          return '<div class="incoming-item">' + esc(iv.label || (item.path + (item.blocked ? "（被本地修改阻止）" : ""))) + "</div>";
        }).join("") +
        '<div class="overview-actions" style="margin-top:8px"><button class="mini accent" id="overviewReceiveBtn" type="button">接收全部新稿件</button></div>' +
      "</div></section>";
    }

    html += '<section class="card"><div class="section-head"><span>项目文档</span><span class="muted">' + files.length + " 份</span></div>";
    if (!files.length) {
      html += '<div class="ws-empty">项目里还没有 Word 文档。</div>';
    } else {
      html += '<div class="pf-list">' + files.map(function (file) {
        var rel = file.path || "";
        var working = file.workingState || "";
        var canCommit = working === "changed" || working === "noCommit";
        var remote = file.remote || {};
        var meta = "";
        if (file.branch) meta += "<span>分支 " + esc(file.branch) + "</span>";
        if (working) meta += '<span class="ws-badge ' + (working === "clean" ? "muted" : "dirty") + '">' + esc(overviewStateLabel(working)) + "</span>";
        if (remote.ahead) meta += '<span class="ws-badge ahead">↑' + esc(remote.ahead) + "</span>";
        if (remote.behind) meta += '<span class="ws-badge behind">↓' + esc(remote.behind) + "</span>";
        if (file.exists === false) meta += '<span class="ws-badge muted">文件不存在</span>';
        return '<div class="pf-row">' +
          '<input type="checkbox" data-pf-check="' + esc(rel) + '"' + (canCommit ? "" : " disabled") + (state.overview.checked[rel] ? " checked" : "") + ' aria-label="选择 ' + esc(rel) + '">' +
          '<div class="pf-main"><div class="pf-path" title="' + esc(rel) + '">' + esc(rel) + "</div>" +
          '<div class="pf-meta">' + meta + "</div></div>" +
          (file.exists === false ? "" : '<button type="button" class="pf-open" data-pf-open="' + esc(projectAbsolutePath(data.root, file.path)) + '">打开</button>') +
        "</div>";
      }).join("") + "</div>";
    }
    html += '<div class="overview-actions" id="overviewRemoteNote" style="margin-top:8px">' +
      (remoteLinked ? '<span class="muted" style="font-size:11.5px">项目已关联远程仓库</span>' : '<span class="muted" style="font-size:11.5px">项目尚未关联远程仓库</span>') +
      '<button class="mini plain" id="overviewRevealBtn" type="button">在 Finder 中显示</button>' +
    "</div></section>";
    root.innerHTML = html;
    bindOverviewEvents();
  }

  function bindOverviewEvents() {
    var root = $("overviewBody");
    if (!root) return;
    var refreshBtn = $("overviewRefreshBtn");
    if (refreshBtn) refreshBtn.addEventListener("click", function () { refresh({ quiet: true }); });
    var revealBtn = $("overviewRevealBtn");
    if (revealBtn) revealBtn.addEventListener("click", function () { if (state.overview.data) reveal(state.overview.data.root); });
    var linkBtn = $("overviewLinkBtn");
    if (linkBtn) linkBtn.addEventListener("click", function () { openLinkRemoteDialog(); });
    var fetchBtn = $("overviewFetchBtn");
    if (fetchBtn) fetchBtn.addEventListener("click", function () { runProjectAction("project/fetch", "正在获取项目远程更新…"); });
    var pushBtn = $("overviewPushBtn");
    if (pushBtn) pushBtn.addEventListener("click", function () { runProjectAction("project/push", "正在推送项目…"); });
    var receiveBtn = $("overviewReceiveBtn");
    if (receiveBtn) receiveBtn.addEventListener("click", function () { runProjectAction("project/receive", "正在接收新稿件…"); });
    var commitBtn = $("overviewCommitBtn");
    if (commitBtn) commitBtn.addEventListener("click", openBatchCommitDialog);
    root.onchange = function (event) {
      var box = event.target && event.target.closest ? event.target.closest("[data-pf-check]") : null;
      if (!box) return;
      var path = box.getAttribute("data-pf-check");
      if (box.checked) state.overview.checked[path] = true; else delete state.overview.checked[path];
    };
    root.onclick = function (event) {
      var open = event.target && event.target.closest ? event.target.closest("[data-pf-open]") : null;
      if (!open) return;
      openWordDoc(open.getAttribute("data-pf-open"));
    };
  }

  async function runProjectAction(endpoint, progressLabel) {
    if (!state.path || state.busy) return;
    setBusy(true);
    setBanner("info", progressLabel);
    try {
      var result = await api(endpoint, { document: state.path });
      clearBanner();
      toast((result && result.message) || "操作完成");
      setBusy(false);
      await refresh({ quiet: true });
      await refreshOverview();
    } catch (error) { clearBanner(); setBusy(false); showError(error); }
  }

  function openBatchCommitDialog() {
    var data = state.overview.data;
    if (!data) return;
    var checked = Object.keys(state.overview.checked || {}).filter(function (p) { return state.overview.checked[p]; });
    if (!checked.length) { toast("请先勾选要提交的已修改文档"); return; }
    openModal({
      title: "批量提交",
      bodyHtml: '<div>将把以下 ' + checked.length + " 份文档的当前内容提交为一个项目版本：</div>" +
        '<ul class="modal-list">' + checked.map(function (p) { return "<li>" + esc(p) + "</li>"; }).join("") + "</ul>" +
        '<label class="field-label">提交说明</label>' +
        '<input id="modalTextInput" class="modal-input" type="text" placeholder="例如：完成第三章并统一参考文献" spellcheck="false" autocomplete="off">',
      okLabel: "提交",
      onOpen: function () { var input = $("modalTextInput"); if (input) input.focus(); },
      onOk: async function () {
        var message = ($("modalTextInput").value || "").trim();
        if (!message) { showModalError("请填写提交说明"); return; }
        closeModal();
        setBusy(true);
        setBanner("info", "正在提交项目文档…");
        try {
          var result = await api("project/commit", { document: state.path, paths: checked, message: message });
          clearBanner();
          toast((result && result.message) || "已提交项目版本");
          setBusy(false);
          state.overview.checked = {};
          await refresh({ quiet: true });
          await refreshOverview();
        } catch (error) { clearBanner(); setBusy(false); showError(error); }
      }
    });
  }

  // ---- 批注与修订 --------------------------------------------------------------------------

  function formatWordDate(value) {
    if (!value) return "";
    try {
      var date = new Date(value);
      if (isNaN(date.getTime())) return String(value);
      function pad(n) { return n < 10 ? "0" + n : "" + n; }
      return (date.getMonth() + 1) + "月" + date.getDate() + "日 " + pad(date.getHours()) + ":" + pad(date.getMinutes());
    } catch (e) { return String(value); }
  }

  function trackedChangeLabel(type) {
    var value = String(type || "").toLowerCase();
    if (value.indexOf("insert") >= 0 || value.indexOf("add") >= 0) return "插入";
    if (value.indexOf("delete") >= 0 || value.indexOf("remove") >= 0) return "删除";
    if (value.indexOf("format") >= 0) return "格式";
    if (value.indexOf("move") >= 0) return "移动";
    return String(type || "修订");
  }

  async function refreshReview(quiet) {
    var notice = $("reviewNotice"), list = $("reviewList"), meta = $("reviewMeta"), badge = $("reviewBadge");
    if (!notice || !list) return;
    if (!state.path) {
      notice.textContent = "请先打开并保存一份 .docx 文档。";
      notice.classList.remove("hidden");
      list.innerHTML = "";
      if (meta) meta.textContent = "";
      if (badge) badge.classList.add("hidden");
      return;
    }
    if (!(window.Word && typeof Word.run === "function")) {
      notice.textContent = "当前环境无法调用 Word API（Office.js 未就绪），无法读取批注和修订。";
      notice.classList.remove("hidden");
      return;
    }
    var review = state.reviews;
    var commentsSupported = !!state.capabilities.comments;
    var revisionsSupported = !!state.capabilities.revisions;
    try {
      var comments = [], revisions = [];
      await Word.run(async function (context) {
        var body = context.document.body;
        var commentColl = null, changeColl = null;
        if (commentsSupported) {
          commentColl = body.getComments();
          commentColl.load("items");
        }
        if (revisionsSupported) {
          changeColl = body.getTrackedChanges();
          changeColl.load("items");
        }
        await context.sync();
        if (commentColl) {
          for (var i = 0; i < commentColl.items.length; i++) {
            var comment = commentColl.items[i];
            comment.load("authorName,content,creationDate");
          }
        }
        if (changeColl) {
          for (var j = 0; j < changeColl.items.length; j++) {
            var change = changeColl.items[j];
            change.load("author,date,type,text");
          }
        }
        if ((commentColl && commentColl.items.length) || (changeColl && changeColl.items.length)) await context.sync();
        if (commentColl) {
          comments = commentColl.items.map(function (c, index) {
            return { kind: "comment", index: index, author: c.authorName || "", date: formatWordDate(c.creationDate), text: c.content || "" };
          });
        }
        if (changeColl) {
          revisions = changeColl.items.map(function (c, index) {
            return { kind: "revision", index: index, author: c.author || "", date: formatWordDate(c.date), type: trackedChangeLabel(c.type), text: c.text || "", desc: "" };
          });
        }
      });
      review.comments = comments;
      review.revisions = revisions;
      review.commentsUnsupported = !commentsSupported;
      review.revisionsUnsupported = !revisionsSupported;
      review.error = "";
    } catch (error) {
      review.error = errorText(error) || String(error && error.message || error);
    }
    renderReview();
  }

  function renderReview() {
    var review = state.reviews;
    var notice = $("reviewNotice"), meta = $("reviewMeta"), badge = $("reviewBadge");
    if (!notice) return;
    var count = review.comments.length + review.revisions.length;
    if (badge) {
      badge.textContent = String(count);
      badge.classList.toggle("hidden", count === 0);
    }
    if (meta) meta.textContent = "批注 " + review.comments.length + " · 修订 " + review.revisions.length;
    var notes = [];
    if (review.commentsUnsupported) notes.push("当前 Word 版本不支持通过加载项读取批注（需要 WordApi 1.4），请在 Word「审阅」选项卡中查看。");
    if (review.revisionsUnsupported) notes.push("当前 Word 版本不支持通过加载项读取或处理修订（需要 WordApi 1.6），请在 Word「审阅」选项卡中处理。");
    if (review.error) notes.push("读取批注/修订失败：" + review.error);
    notice.textContent = notes.join("\n");
    notice.classList.toggle("hidden", notes.length === 0);
    var acceptAll = $("acceptAllRevsBtn"), rejectAll = $("rejectAllRevsBtn");
    var canTrack = !review.revisionsUnsupported && review.revisions.length > 0;
    if (acceptAll) { acceptAll.classList.remove("hidden"); acceptAll.disabled = !canTrack; }
    if (rejectAll) { rejectAll.classList.remove("hidden"); rejectAll.disabled = !canTrack; }
    renderReviewList();
  }

  function renderReviewList() {
    var list = $("reviewList");
    if (!list) return;
    if (!state.path) { list.innerHTML = '<div class="rv-empty">请先打开并保存一份 .docx 文档。</div>'; return; }
    var review = state.reviews;
    var filter = review.filter || "all";
    var items = [];
    if (filter !== "revisions") review.comments.forEach(function (c) { items.push({ kind: "comment", data: c }); });
    if (filter !== "comments") review.revisions.forEach(function (r) { items.push({ kind: "revision", data: r }); });
    if (!items.length) {
      var hint = review.error ? "读取失败，请检查文档状态后点击「刷新」重试。" :
        (review.commentsUnsupported || review.revisionsUnsupported ? "当前功能受 Word 版本限制，详见上方说明。" : "当前文档里没有" + (filter === "comments" ? "批注" : filter === "revisions" ? "修订" : "批注或修订") + "。");
      list.innerHTML = '<div class="rv-empty">' + esc(hint) + "</div>";
      return;
    }
    list.innerHTML = items.map(function (item) {
      var d = item.data;
      if (item.kind === "comment") {
        return '<div class="rv-item comment">' +
          '<div class="rv-head"><span class="rv-kind">批注</span><span>' + esc(d.author || "未知作者") + "</span><span>" + esc(d.date || "") + "</span></div>" +
          '<div class="rv-text">' + esc(d.text || "（无内容）") + "</div>" +
          '<div class="rv-actions"><button type="button" class="mini" data-rv-locate="comment:' + d.index + '">定位到批注</button></div>' +
        "</div>";
      }
      var content = d.text ? esc(d.text) : (d.desc ? esc(d.desc) : "（修订内容）");
      return '<div class="rv-item revision">' +
        '<div class="rv-head"><span class="rv-kind">修订 · ' + esc(d.type || "") + "</span><span>" + esc(d.author || "未知作者") + "</span><span>" + esc(d.date || "") + "</span></div>" +
        '<div class="rv-text">' + content + "</div>" +
        '<div class="rv-actions"><button type="button" class="mini accent" data-rv-accept="' + d.index + '">接受</button>' +
        '<button type="button" class="mini danger-text" data-rv-reject="' + d.index + '">拒绝</button></div>' +
      "</div>";
    }).join("");
  }

  async function locateComment(index) {
    if (!(window.Word && typeof Word.run === "function") || !state.capabilities.comments) {
      toast("当前 Word 版本不支持定位批注");
      return;
    }
    try {
      await Word.run(async function (context) {
        var comments = context.document.body.getComments();
        comments.load("items");
        await context.sync();
        var comment = comments.items[index];
        if (!comment) throw new Error("该批注已不存在，请刷新列表");
        if (typeof comment.getRange === "function") {
          var range = comment.getRange();
          if (range && typeof range.select === "function") range.select();
          await context.sync();
        } else {
          throw new Error("当前 Word 版本不支持跳转到批注位置");
        }
      });
      toast("已定位到批注");
    } catch (error) {
      showError(error);
    }
  }

  async function resolveRevision(index, accept) {
    if (!(window.Word && typeof Word.run === "function") || !state.capabilities.revisions) {
      toast("当前 Word 版本不支持处理修订");
      return;
    }
    if (state.busy) return;
    setBusy(true);
    clearBanner();
    try {
      await Word.run(async function (context) {
        var changes = context.document.body.getTrackedChanges();
        changes.load("items");
        await context.sync();
        var change = changes.items[index];
        if (!change) throw new Error("该修订已不存在，请刷新列表");
        if (accept) change.accept(); else change.reject();
        await context.sync();
      });
      await saveOrExplain();
      toast(accept ? "已接受该修订" : "已拒绝该修订");
      setBusy(false);
      await refreshReview(true);
      refresh({ quiet: true });
    } catch (error) {
      setBusy(false);
      if (error && error.local) setBanner("error", errorText(error));
      else showError(error);
    }
  }

  async function resolveAllRevisions(accept) {
    if (!(window.Word && typeof Word.run === "function") || !state.capabilities.revisions) {
      toast("当前 Word 版本不支持处理修订");
      return;
    }
    if (state.busy) return;
    setBusy(true);
    clearBanner();
    try {
      await Word.run(async function (context) {
        var changes = context.document.body.getTrackedChanges();
        changes.load("items");
        await context.sync();
        if (!changes.items.length) { return; }
        if (accept) changes.acceptAll(); else changes.rejectAll();
        await context.sync();
      });
      await saveOrExplain();
      toast(accept ? "已接受全部修订" : "已拒绝全部修订");
      setBusy(false);
      await refreshReview(true);
      refresh({ quiet: true });
    } catch (error) {
      setBusy(false);
      if (error && error.local) setBanner("error", errorText(error));
      else showError(error);
    }
  }

  // ---- 差异摘要 ----------------------------------------------------------------------------

  async function openDiffSummary(revision) {
    if (!state.path || !state.status || state.busy) return;
    setBusy(true);
    clearBanner();
    try {
      var body = { document: state.path };
      if (revision) body.revision = revision.id;
      var summary = await api("version/diff-summary", body);
      setBusy(false);
      if (summary.unchanged) {
        toast(revision ? "该提交与它的上一版本相比没有内容变化" : "当前内容与最新提交完全相同");
        return;
      }
      var view = summary.view || {};
      var stats = [];
      if (summary.addedParagraphs) stats.push('<span class="diff-stat add">新增段落 +' + esc(summary.addedParagraphs) + "</span>");
      if (summary.removedParagraphs) stats.push('<span class="diff-stat del">删除段落 -' + esc(summary.removedParagraphs) + "</span>");
      if (summary.modifiedParagraphs) stats.push('<span class="diff-stat">修改段落 ' + esc(summary.modifiedParagraphs) + "</span>");
      if (summary.formattingChanges) stats.push('<span class="diff-stat">格式变化 ' + esc(summary.formattingChanges) + "</span>");
      if (summary.mediaAdded) stats.push('<span class="diff-stat add">新增媒体 +' + esc(summary.mediaAdded) + "</span>");
      if (summary.mediaRemoved) stats.push('<span class="diff-stat del">删除媒体 -' + esc(summary.mediaRemoved) + "</span>");
      if (summary.tablesDelta) stats.push('<span class="diff-stat">表格 ' + (summary.tablesDelta > 0 ? "+" : "") + esc(summary.tablesDelta) + "</span>");
      if (summary.commentsDelta) stats.push('<span class="diff-stat">批注 ' + (summary.commentsDelta > 0 ? "+" : "") + esc(summary.commentsDelta) + "</span>");
      var diffText = String(summary.diffText || "");
      if (diffText.length > 12000) diffText = diffText.slice(0, 12000) + "\n…（差异较长，已截断；完整内容可点击「预览」或「另存」后查看）";
      var glance = view.glance || view.subtitle || summary.suggestedBody || "";
      var html = '<div class="diff-summary">' +
        (glance ? '<div class="diff-glance">' + esc(glance) + "</div>" : "") +
        (stats.length ? '<div class="diff-stats">' + stats.join("") + "</div>" : "") +
        (diffText ? '<pre class="diff-text">' + esc(diffText) + "</pre>" : '<div class="muted" style="font-size:12px">该版本只有元数据或格式变化，没有可显示的段落差异。</div>') +
      "</div>";
      var title = revision ? "对比：" + String(revision.shortId || revision.subject || "") : "对比最新提交";
      openModal({
        title: title,
        bodyHtml: html,
        hideOk: true,
        cancelLabel: "关闭",
        onCancel: closeModal
      });
      var modalCancel = $("modalCancel");
      if (modalCancel) modalCancel.textContent = "关闭";
    } catch (error) {
      setBusy(false);
      showError(error);
    }
  }

  async function compareSelectedRevisions() {
    if (!state.path || !state.status || state.busy) return;
    var chosen = state.selectedRevs || [];
    if (chosen.length !== 2) { toast("请勾选两条提交再对比"); return; }
    var history = state.status.history || [];
    var first = history.find(function (r) { return r.id === chosen[0]; });
    var second = history.find(function (r) { return r.id === chosen[1]; });
    if (!first || !second) return;
    setBusy(true);
    clearBanner();
    try {
      var result = await api("version/compare", { document: state.path, revision: first.id, other: second.id });
      setBusy(false);
      openModal({
        title: "对比两个版本",
        bodyHtml: '<div>已把两个版本分别提取为临时 .docx 文件，可在 Word 或 Finder 中查看：</div>' +
          '<div class="quote">' + esc(first.shortId || first.id) + " · " + esc(first.subject || "") +
            '<div class="quote-meta">' + esc(first.dateText || "") + "</div></div>" +
          '<div class="quote">' + esc(second.shortId || second.id) + " · " + esc(second.subject || "") +
            '<div class="quote-meta">' + esc(second.dateText || "") + "</div></div>" +
          '<div class="modal-note">版本一：' + esc(result.original || "") + "<br>版本二：" + esc(result.revised || "") + "</div>" +
          '<div class="overview-actions" style="margin-top:10px">' +
            '<button type="button" class="mini" id="compareRevealOriginal">显示版本一</button>' +
            '<button type="button" class="mini" id="compareRevealRevised">显示版本二</button>' +
            '<button type="button" class="mini accent" id="compareOpenOriginal">用 Word 打开版本一</button>' +
            '<button type="button" class="mini accent" id="compareOpenRevised">用 Word 打开版本二</button>' +
          "</div>",
        hideOk: true,
        cancelLabel: "关闭",
        onOpen: function () {
          var a = $("compareRevealOriginal"), b = $("compareRevealRevised"), c = $("compareOpenOriginal"), d = $("compareOpenRevised");
          if (a) a.addEventListener("click", function () { reveal(result.original); });
          if (b) b.addEventListener("click", function () { reveal(result.revised); });
          if (c) c.addEventListener("click", function () { openWordDoc(result.original); });
          if (d) d.addEventListener("click", function () { openWordDoc(result.revised); });
        }
      });
    } catch (error) {
      setBusy(false);
      showError(error);
    }
  }

  // ---- 设置 --------------------------------------------------------------------------------

  async function loadSettings() {
    var root = $("settingsBody");
    if (!root) return;
    root.innerHTML = '<section class="card"><div class="ws-empty">正在读取服务信息…</div></section>';
    try {
      var info = await api("info", {});
      var stats = null;
      try { stats = await api("storage/stats", state.path ? { document: state.path } : {}); } catch (e) { stats = null; }
      state.settings = { info: info, stats: stats };
      renderSettings();
    } catch (error) {
      root.innerHTML = '<section class="card"><div class="ws-empty">读取设置失败：' + esc(errorText(error)) + "</div></section>";
    }
  }

  function formatBytes(bytes) {
    var n = Number(bytes || 0);
    if (n < 1024) return n + " B";
    var units = ["KB", "MB", "GB", "TB"];
    var i = -1;
    do { n = n / 1024; i++; } while (n >= 1024 && i < units.length - 1);
    return n.toFixed(n >= 10 ? 1 : 2) + " " + units[i];
  }

  function renderSettings() {
    var root = $("settingsBody");
    var data = state.settings;
    if (!root || !data) return;
    var info = data.info || {};
    var stats = data.stats || {};
    var git = info.git || {};
    var docHistory = stats.documentHistory || {};
    var capabilities = state.capabilities || {};
    function cap(value) { return value ? "支持" : "不支持（需较新 Word）"; }
    var html = "";
    html += '<section class="card settings-block">' +
      "<h3>服务信息</h3>" +
      '<dl class="kv">' +
        "<dt>服务版本</dt><dd>" + esc(info.version || "-") + "</dd>" +
        "<dt>运行系统</dt><dd>" + esc((info.os || "-") + " / " + (info.arch || "-")) + "</dd>" +
        "<dt>数据目录</dt><dd>" + esc(info.dataDirectory || "-") + "</dd>" +
        "<dt>日志目录</dt><dd>" + esc(info.logDirectory || "-") + "</dd>" +
        "<dt>Git</dt><dd>" + (git.found ? esc((git.version || "") + " · " + (git.path || "")) : "未找到 Git") + "</dd>" +
      "</dl>" +
      '<div class="settings-actions">' +
        '<button type="button" class="mini" id="settingsRevealDataBtn">打开数据目录</button>' +
        '<button type="button" class="mini" id="settingsRevealLogsBtn">打开日志目录</button>' +
        '<button type="button" class="mini" id="settingsRefreshBtn">刷新</button>' +
      "</div>" +
    "</section>";

    html += '<section class="card settings-block">' +
      "<h3>存储与缓存</h3>" +
      (stats.summary ? '<div class="diff-glance">' + esc(stats.summary) + "</div>" : "") +
      '<dl class="kv">' +
        "<dt>历史仓库</dt><dd>" + esc(formatBytes(stats.repositoriesBytes)) + "（" + esc(stats.repositoriesCount || 0) + " 个）</dd>" +
        "<dt>临时会话</dt><dd>" + esc(formatBytes(stats.sessionsBytes)) + "（" + esc(stats.sessionsCount || 0) + " 个）</dd>" +
        "<dt>日志</dt><dd>" + esc(formatBytes(stats.logsBytes)) + "（" + esc(stats.logsCount || 0) + " 个）</dd>" +
        "<dt>合计</dt><dd>" + esc(formatBytes(stats.totalBytes)) + "</dd>" +
      "</dl>" +
      '<div class="settings-actions">' +
        '<button type="button" class="mini" id="settingsCleanCacheBtn">清理缓存</button>' +
        '<button type="button" class="mini danger-text" id="settingsDeleteHistoryBtn"' + (docHistory.canDelete ? "" : " disabled") + ">删除本文档历史…</button>" +
      "</div>" +
      '<div class="br-note">' + esc(docHistory.summary || "清理缓存只删除临时预览/比较副本，不会动历史记录或你的文档。") + "</div>" +
    "</section>";

    html += '<section class="card settings-block">' +
      "<h3>Word 能力</h3>" +
      '<dl class="kv">' +
        "<dt>批注读取</dt><dd>" + cap(capabilities.comments) + "</dd>" +
        "<dt>修订处理</dt><dd>" + cap(capabilities.revisions) + "</dd>" +
        "<dt>直接打开文档</dt><dd>" + cap(capabilities.openDocument) + "</dd>" +
      "</dl>" +
      '<div class="br-note">Mac 版 Word 的加载项只能使用一个任务窗格；左、右窗格在 WordGit for Mac 中合并为顶部「版本 / 项目 / 概览 / 审阅 / 设置」视图切换。</div>' +
    "</section>";

    root.innerHTML = html;
    var revealData = $("settingsRevealDataBtn");
    if (revealData) revealData.addEventListener("click", function () { reveal(info.dataDirectory); });
    var revealLogs = $("settingsRevealLogsBtn");
    if (revealLogs) revealLogs.addEventListener("click", function () { reveal(info.logDirectory); });
    var refreshBtn = $("settingsRefreshBtn");
    if (refreshBtn) refreshBtn.addEventListener("click", function () { loadSettings(); });
    var cleanBtn = $("settingsCleanCacheBtn");
    if (cleanBtn) cleanBtn.addEventListener("click", cleanCache);
    var deleteBtn = $("settingsDeleteHistoryBtn");
    if (deleteBtn) deleteBtn.addEventListener("click", function () { askDeleteDocumentHistory(docHistory); });
  }

  function cleanCache() {
    openModal({
      title: "清理缓存",
      bodyHtml: "<div>将删除临时预览/对比副本和其他闲置缓存文件。</div>" +
        '<div class="modal-note">不会删除任何提交历史、分支、远程仓库，也不会改动你的 .docx 文档。</div>',
      okLabel: "清理",
      onOk: async function () {
        closeModal();
        setBusy(true);
        try {
          var result = await api("storage/clean-cache", {});
          toast((result && result.message) || "缓存已清理");
          setBusy(false);
          loadSettings();
        } catch (error) { setBusy(false); showError(error); }
      }
    });
  }

  function askDeleteDocumentHistory(docHistory) {
    if (!docHistory || !docHistory.canDelete) { toast("当前文档历史不可删除"); return; }
    var fileName = docHistory.fileName || baseName(state.path || "");
    openModal({
      title: "删除本文档历史",
      bodyHtml: "<div>将永久删除 <b>" + esc(fileName) + "</b> 的 WordGit 本地历史仓库（提交记录、分支、标签）；<b>不会删除或改动你的 .docx 文档本身</b>。</div>" +
        '<div class="modal-note">此操作不可撤销，建议先确认远程仓库已推送重要版本。</div>' +
        '<label class="field-label" style="margin-top:8px">请输入文件名确认</label>' +
        '<input id="modalTextInput" class="modal-input" type="text" placeholder="' + esc(fileName) + '" spellcheck="false" autocomplete="off">' +
        '<label style="display:flex;gap:6px;align-items:flex-start;margin-top:8px;font-size:12px;line-height:1.5"><input type="checkbox" id="modalAckCheck"><span>我已知晓此操作不可撤销，确认删除本地历史。</span></label>',
      okLabel: "永久删除",
      okClass: "danger",
      onOpen: function () { var input = $("modalTextInput"); if (input) input.focus(); },
      onOk: async function () {
        var typed = ($("modalTextInput").value || "").trim();
        var ack = $("modalAckCheck") && $("modalAckCheck").checked;
        if (typed !== fileName) { showModalError("输入的文件名与当前文档不一致"); return; }
        if (!ack) { showModalError("请勾选确认项"); return; }
        closeModal();
        setBusy(true);
        try {
          await api("storage/delete-document-history", { document: state.path, confirmName: fileName, acknowledged: true });
          toast("本文档历史已删除");
          setBusy(false);
          await refresh({ quiet: true });
          loadSettings();
        } catch (error) { setBusy(false); showError(error); }
      }
    });
  }

  // ---- 事件绑定（新增） ---------------------------------------------------------------------

  function bindExtraEvents() {
    var nav = $("viewNav");
    if (nav) {
      nav.addEventListener("click", function (event) {
        var btn = event.target && event.target.closest ? event.target.closest(".nav-btn") : null;
        if (!btn) return;
        setView(btn.getAttribute("data-view"));
      });
    }

    var compareLatest = $("compareLatestBtn");
    if (compareLatest) compareLatest.addEventListener("click", function () { openDiffSummary(null); });
    var quickImport = $("quickImportBtn");
    if (quickImport) quickImport.addEventListener("click", function () { if (state.status) openImportDialog(); });
    var quickBranch = $("quickBranchBtn");
    if (quickBranch) quickBranch.addEventListener("click", function () { if (state.status) openBranchDialog(); });
    var openReviewView = $("openReviewViewBtn");
    if (openReviewView) openReviewView.addEventListener("click", function () { setView("review"); });

    var historySearch = $("historySearch");
    if (historySearch) {
      historySearch.addEventListener("input", function () {
        state.historyQuery = historySearch.value || "";
        if (state.status) renderGraph(state.status);
      });
    }
    var historyFilter = $("historyFilter");
    if (historyFilter) {
      historyFilter.addEventListener("change", function () {
        state.historyBranch = historyFilter.value || "all";
        if (state.status) renderGraph(state.status);
      });
    }
    var compareSelected = $("compareSelectedBtn");
    if (compareSelected) compareSelected.addEventListener("click", compareSelectedRevisions);
    var compareClear = $("compareClearBtn");
    if (compareClear) compareClear.addEventListener("click", function () {
      state.selectedRevs = [];
      if (state.status) renderGraph(state.status);
    });

    var graph = $("graph");
    if (graph) {
      graph.addEventListener("click", function (event) {
        var action = event.target && event.target.closest ? event.target.closest("[data-act]") : null;
        if (action) {
          event.stopPropagation();
          var rev = revisionAt(Number(action.getAttribute("data-index")));
          if (!rev) return;
          var act = action.getAttribute("data-act");
          if (act === "preview") previewRevision(rev);
          else if (act === "diff") openDiffSummary(rev);
          else if (act === "export") exportRevision(rev);
          else if (act === "restore") askRestore(rev);
          return;
        }
        var row = event.target && event.target.closest ? event.target.closest(".commit-row") : null;
        if (!row) return;
        var revId = row.getAttribute("data-rev");
        if (!revId) return;
        var current = state.selectedRevs || [];
        if (current.indexOf(revId) >= 0) state.selectedRevs = current.filter(function (id) { return id !== revId; });
        else if (current.length < 2) state.selectedRevs = current.concat([revId]);
        else state.selectedRevs = [current[1], revId];
        if (state.status) renderGraph(state.status);
      });
    }

    // 项目侧栏
    var chooseFolder = $("chooseFolderBtn");
    if (chooseFolder) chooseFolder.addEventListener("click", chooseProjectFolder);
    var openFolder = $("openFolderBtn");
    if (openFolder) openFolder.addEventListener("click", openFolderFromInput);
    var folderInput = $("projectFolderInput");
    if (folderInput) folderInput.addEventListener("keydown", function (event) {
      if (event.key === "Enter") { event.preventDefault(); openFolderFromInput(); }
    });
    var projectRefresh = $("projectRefreshBtn");
    if (projectRefresh) projectRefresh.addEventListener("click", function () {
      var input = $("projectFolderInput");
      if (input && input.value.trim()) loadWorkspace(input.value.trim());
    });
    var projectMake = $("projectMakeBtn");
    if (projectMake) projectMake.addEventListener("click", askMakeProject);
    var projectOverview = $("projectOverviewBtn");
    if (projectOverview) projectOverview.addEventListener("click", function () { setView("overview"); });
    var cloneRepo = $("cloneRepoBtn");
    if (cloneRepo) cloneRepo.addEventListener("click", openCloneDialog);
    var projectReveal = $("projectRevealBtn");
    if (projectReveal) projectReveal.addEventListener("click", function () {
      var target = state.workspace.selected || state.workspace.folder;
      if (target) reveal(target);
    });
    var newDocBtn = $("wsNewDocBtn");
    if (newDocBtn) newDocBtn.addEventListener("click", askNewDocument);
    var newFolderBtn = $("wsNewFolderBtn");
    if (newFolderBtn) newFolderBtn.addEventListener("click", askNewFolder);
    var renameBtn = $("wsRenameBtn");
    if (renameBtn) renameBtn.addEventListener("click", askRenameSelected);
    var duplicateBtn = $("wsDuplicateBtn");
    if (duplicateBtn) duplicateBtn.addEventListener("click", duplicateSelected);
    var trashBtn = $("wsTrashBtn");
    if (trashBtn) trashBtn.addEventListener("click", askTrashSelected);

    var tree = $("workspaceTree");
    if (tree) {
      tree.addEventListener("click", function (event) {
        var open = event.target && event.target.closest ? event.target.closest("[data-ws-open]") : null;
        if (open) { event.stopPropagation(); openWordDoc(open.getAttribute("data-ws-open")); return; }
        var row = event.target && event.target.closest ? event.target.closest(".ws-item") : null;
        if (!row) return;
        var path = row.getAttribute("data-path");
        if (row.getAttribute("data-dir") === "1") {
          state.workspace.selected = path;
          toggleWorkspaceFolder(path);
        } else {
          state.workspace.selected = path;
          renderProject();
        }
      });
      tree.addEventListener("dblclick", function (event) {
        var row = event.target && event.target.closest ? event.target.closest(".ws-item") : null;
        if (!row) return;
        if (row.getAttribute("data-dir") === "1") return;
        openWordDoc(row.getAttribute("data-path"));
      });
    }
    var recentBox = $("recentDocs");
    if (recentBox) {
      recentBox.addEventListener("click", function (event) {
        var show = event.target && event.target.closest ? event.target.closest("[data-recent-reveal]") : null;
        if (show) { event.stopPropagation(); reveal(show.getAttribute("data-recent-reveal")); return; }
        var row = event.target && event.target.closest ? event.target.closest("[data-recent-open]") : null;
        if (row) openWordDoc(row.getAttribute("data-recent-open"));
      });
    }

    // 批注与修订
    var reviewRefresh = $("reviewRefreshBtn");
    if (reviewRefresh) reviewRefresh.addEventListener("click", function () { refreshReview(false); });
    var reviewImport = $("reviewImportBtn");
    if (reviewImport) reviewImport.addEventListener("click", function () {
      if (!state.path || !state.status) { toast("请先打开并保存一份 .docx 文档，再导入返稿"); return; }
      openImportDialog();
    });
    var reviewFilter = $("reviewFilter");
    if (reviewFilter) reviewFilter.addEventListener("click", function (event) {
      var btn = event.target && event.target.closest ? event.target.closest("button[data-rfilter]") : null;
      if (!btn) return;
      var filter = btn.getAttribute("data-rfilter");
      state.reviews.filter = filter;
      var siblings = reviewFilter.querySelectorAll("button");
      for (var i = 0; i < siblings.length; i++) siblings[i].classList.toggle("active", siblings[i] === btn);
      renderReviewList();
    });
    var reviewList = $("reviewList");
    if (reviewList) reviewList.addEventListener("click", function (event) {
      var locate = event.target && event.target.closest ? event.target.closest("[data-rv-locate]") : null;
      if (locate) {
        var parts = String(locate.getAttribute("data-rv-locate") || "").split(":");
        if (parts[0] === "comment") locateComment(Number(parts[1]));
        return;
      }
      var accept = event.target && event.target.closest ? event.target.closest("[data-rv-accept]") : null;
      if (accept) { resolveRevision(Number(accept.getAttribute("data-rv-accept")), true); return; }
      var reject = event.target && event.target.closest ? event.target.closest("[data-rv-reject]") : null;
      if (reject) { resolveRevision(Number(reject.getAttribute("data-rv-reject")), false); }
    });
    var acceptAll = $("acceptAllRevsBtn");
    if (acceptAll) acceptAll.addEventListener("click", function () { resolveAllRevisions(true); });
    var rejectAll = $("rejectAllRevsBtn");
    if (rejectAll) rejectAll.addEventListener("click", function () { resolveAllRevisions(false); });
  }

  function fatal(message) {
    showEmpty("WordGit 无法启动", message);
  }

  function start() {
    els.app = $("app");
    els.docName = $("docName");
    els.refreshBtn = $("refreshBtn");
    els.banner = $("banner");
    els.commitCard = $("commitCard");
    els.stateChip = $("stateChip");
    els.branchBtn = $("branchBtn");
    els.branchLabel = $("branchLabel");
    els.remoteCard = $("remoteCard");
    els.remoteCaption = $("remoteCaption");
    els.remoteEditBtn = $("remoteEditBtn");
    els.remoteLinkBtn = $("remoteLinkBtn");
    els.remoteFetchBtn = $("remoteFetchBtn");
    els.remotePullBtn = $("remotePullBtn");
    els.remotePushBtn = $("remotePushBtn");
    els.collabCard = $("collabCard");
    els.importReviewBtn = $("importReviewBtn");
    els.mergeBranchBtn = $("mergeBranchBtn");
    els.reviewFilePicker = $("reviewFilePicker");
    els.message = $("message");
    els.commitBtn = $("commitBtn");
    els.historySec = $("historySec");
    els.countLabel = $("countLabel");
    els.reminder = $("reminder");
    els.graph = $("graph");
    els.empty = $("empty");
    els.emptyTitle = $("emptyTitle");
    els.emptyText = $("emptyText");
    els.toast = $("toast");
    els.graphContent = $("graphContent");
    detectCapabilities();
    renderRecentDocs();
    bindEvents();
    bindExtraEvents();
    installRibbonWatcher();
    var params = parseQuery();
    state.pendingAction = params.action || "";
    if (params.view) setView(params.view);
    showEmpty("正在读取文档…", "");
    refresh().then(flushPendingAction);
  }

  function boot() {
    if (!window.Office || typeof Office.onReady !== "function") {
      // 页面结构就绪后显示错误（Office.js 未加载，离线或被拦截）
      document.addEventListener("DOMContentLoaded", function () {
        els.empty = $("empty"); els.emptyTitle = $("emptyTitle"); els.emptyText = $("emptyText");
        els.commitCard = $("commitCard"); els.historySec = $("historySec");
        fatal("未能加载 Office.js（需要联网访问 Microsoft CDN）。\n请检查网络后重新打开面板。");
      });
      return;
    }
    Office.onReady(function (info) {
      if (!info || (info.host && info.host !== Office.HostType.Word)) {
        document.addEventListener("DOMContentLoaded", function () {
          els.empty = $("empty"); els.emptyTitle = $("emptyTitle"); els.emptyText = $("emptyText");
          els.commitCard = $("commitCard"); els.historySec = $("historySec");
          fatal("请在 Microsoft Word 中使用本面板。");
        });
        return;
      }
      if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", start);
      else start();
    });
  }

  boot();
})();