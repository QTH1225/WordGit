// FunctionFile for the WordGit add-in manifest.
//
// The ribbon button uses a ShowTaskpane action, so Office only needs this page to load and
// finish `Office.onReady`; the task pane itself is taskpane.html.
(function () {
  "use strict";
  if (typeof Office !== "undefined" && typeof Office.onReady === "function") {
    Office.onReady(function () { /* ShowTaskpane 由 Office 直接打开，无需在这里做任何事 */ });
  }
})();
