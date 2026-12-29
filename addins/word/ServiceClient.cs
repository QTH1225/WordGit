using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WordGit
{
    // A failure reported by the local core. Kind mirrors the service error kinds (invalid, data,
    // timeout, cancelled, io, request, forbidden); Code is the kernel's stable error code
    // (crates/wordgit/src/hints.rs) and Hint its troubleshooting advice or null.
    internal sealed class ServiceException : Exception
    {
        internal readonly string Kind;
        internal readonly string Code;
        internal readonly string Hint;
        internal readonly bool Retryable;

        internal ServiceException(string message, string kind, bool retryable = false, string code = null, string hint = null) : base(message)
        {
            Kind = String.IsNullOrEmpty(kind) ? "io" : kind;
            Code = String.IsNullOrEmpty(code) ? null : code;
            Hint = String.IsNullOrEmpty(hint) ? null : hint;
            Retryable = retryable;
        }

        internal bool IsCancelled { get { return Kind == "cancelled"; } }

        // An error response body { error, kind, code, hint } with its HTTP status.
        internal static ServiceException FromResponse(Dictionary<string, object> body, int status)
        {
            var message = Json.String(body, "error");
            return new ServiceException(
                String.IsNullOrEmpty(message) ? UiText.Format(UiText.ServiceStatusError, status) : message,
                Json.String(body, "kind"), status == (int)HttpStatusCode.Unauthorized,
                Json.String(body, "code"), Json.String(body, "hint"));
        }
    }

    // The kernel's classification of a message: { code, hint } from ui/hint.
    internal sealed class ErrorHint
    {
        internal string Code, Hint;

        internal static ErrorHint From(Dictionary<string, object> value)
        {
            if (value == null) return null;
            return new ErrorHint { Code = Json.String(value, "code"), Hint = Json.String(value, "hint") };
        }
    }

    // Remote synchronisation of one document's current branch.
    internal enum RemoteSync { Fetch, Pull, Push }

    // The local WordGit core: a 127.0.0.1 HTTP service. The add-in starts it on
    // demand, reads the shared service.json, and retries a call once after a
    // restart (the service rotates its token every time it starts).
    internal sealed class ServiceClient
    {
        internal const int DefaultPort = 47821;
        private static readonly object Gate = new object();
        private static readonly string DefaultRoot =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WordGit");
        private static HttpClient CreateLoopbackClient(TimeSpan timeout)
        {
            var handler = new HttpClientHandler { UseProxy = false };
            var client = new HttpClient(handler, false) { Timeout = timeout };
            client.DefaultRequestHeaders.ExpectContinue = false;
            return client;
        }

        private static readonly HttpClient Http = CreateLoopbackClient(TimeSpan.FromMinutes(10));
        // Long cancellable/network operations (MinGit download, remote sync with 15-minute login wait,
        // slow initial clone, data-directory migration) are bounded by kernel idle timeouts and explicit cancel.
        private static readonly HttpClient LongRunning = CreateLoopbackClient(Timeout.InfiniteTimeSpan);
        private static readonly HttpClient Quick = CreateLoopbackClient(TimeSpan.FromSeconds(4));
        private static readonly HttpClient Hinting = CreateLoopbackClient(TimeSpan.FromSeconds(2));
        private static ServiceClient current;

        private readonly int port;
        private readonly string address;
        private readonly string token;

        private ServiceClient(int port, string token)
        {
            this.port = port;
            address = "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
            this.token = token;
        }

        internal static string Root
        {
            get
            {
                var home = Environment.GetEnvironmentVariable("WORDGIT_HOME");
                return String.IsNullOrEmpty(home) ? DefaultRoot : home;
            }
        }

        private static string ServiceFile { get { return Path.Combine(Root, "service.json"); } }

        // Returns the shared client, discovering or starting the core when needed.
        // Callers never dispose it; a restart is picked up by the retry in Call.
        internal static ServiceClient Connect()
        {
            lock (Gate)
            {
                if (current != null) return current;
                current = Discover();
                return current;
            }
        }

        internal static void Forget()
        {
            lock (Gate)
            {
                current = null;
            }
        }

        // Convenience for building a request body: Args("document", path, "revision", id).
        internal static Dictionary<string, object> Args(params object[] pairs)
        {
            var result = new Dictionary<string, object>();
            for (var index = 0; index + 1 < pairs.Length; index += 2) result[(string)pairs[index]] = pairs[index + 1];
            return result;
        }

        internal DocumentStatus Status(string document, bool unsaved = false)
        {
            return DocumentStatus.From(Call("status", Args("document", document, "unsaved", unsaved)));
        }

        // The working-copy line of a lightweight status request (no history read). `unsaved`:
        // Word holds edits not yet on disk (only affects the uncommitted-work reminder).
        internal WorkingView WorkingState(string document, bool unsaved = false)
        {
            return WorkingView.From(Call("status", Args("document", document, "workingOnly", true, "unsaved", unsaved)));
        }

        // ---- settings shared with WPS (crates/wordgit/src/settings.rs) ----

        internal AppSettings GetSettings()
        {
            return AppSettings.From(Call("settings/get", Args()));
        }

        // `patch` holds only the sections to change, e.g. { "ai": { "apiKey": "…" } }.
        internal AppSettings SaveSettings(Dictionary<string, object> patch)
        {
            return AppSettings.From(Call("settings/set", patch));
        }

        // The decrypted AI API key, fetched right before an AI request; never stored in the add-in.
        internal string ApiKey()
        {
            return Json.String(Call("settings/secret", Args()), "apiKey") ?? "";
        }

        // Writes a redacted diagnostics .zip (kernel adds its own environment and logs).
        internal string ExportDiagnostics(string report, string clientLog, string target)
        {
            var body = Args("report", report ?? "", "clientLog", clientLog ?? "", "client", "word");
            if (!String.IsNullOrEmpty(target)) body["target"] = target;
            return Json.String(Call("diagnostics/export", body), "file");
        }

        // Commits several project documents with one message.
        internal ProjectCommitResult ProjectCommit(string folder, string[] paths, string message, string author)
        {
            return ProjectCommitResult.From(Call("project/commit", Args("folder", folder, "paths", paths, "message", message, "author", author)));
        }

        internal ServiceInfo Info()
        {
            return ServiceInfo.From(Call("info", Args()));
        }

        internal GitInfo GitStatus()
        {
            return GitInfo.From(Call("git/status", Args()));
        }

        internal StorageStats StorageStats(string document = null)
        {
            var body = String.IsNullOrEmpty(document) ? Args() : Args("document", document);
            return WordGit.StorageStats.From(Call("storage/stats", body));
        }

        internal CacheCleanResult CleanCache()
        {
            return WordGit.CacheCleanResult.From(Call("storage/clean-cache", Args()));
        }

        internal Dictionary<string, object> Bindings(string action, string document, string key = "", string token = "", string target = "")
        {
            return CallLong("storage/bindings", Args("action", action, "document", document ?? "",
                "key", key, "token", token, "target", target));
        }

        internal DeleteHistoryResult DeleteDocumentHistory(string document, string confirmName, bool acknowledged)
        {
            return WordGit.DeleteHistoryResult.From(Call("storage/delete-document-history",
                Args("document", document ?? "", "confirmName", confirmName ?? "", "acknowledged", acknowledged)));
        }

        // Downloads the pinned MinGit (archive == null) or installs it from a local ZIP.
        internal string InstallGit(string archive, string operation)
        {
            var body = String.IsNullOrEmpty(archive) ? Args("operation", operation) : Args("archive", archive, "operation", operation);
            return Json.String(CallLong("git/install", body), "message");
        }

        // Best-effort poll for an active operation's progress; never starts the kernel and returns null when idle.
        internal static OperationProgress TryOperationProgress(string operation)
        {
            if (String.IsNullOrEmpty(operation)) return null;
            try
            {
                ServiceClient client;
                lock (Gate) client = current;
                if (client == null) client = FromServiceFile();
                if (client == null) return null;
                using (var request = client.CreateRequest("operation/progress", Json.Send(Args("operation", operation))))
                using (var response = Hinting.SendAsync(request).GetAwaiter().GetResult())
                {
                    if (!response.IsSuccessStatusCode) return null;
                    return OperationProgress.From(Json.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult()));
                }
            }
            catch (Exception) { return null; }
        }

        // Best-effort probe used by diagnostics; never starts or blocks waiting for a stopped service.
        internal static ServiceInfo TryReadRunningInfo(out string errorMessage)
        {
            errorMessage = null;
            try
            {
                var running = FromServiceFile();
                if (running == null) { errorMessage = UiText.ServiceNotStarted; return null; }
                return ServiceInfo.From(running.CallOnce("info", Json.Send(Args()), Quick));
            }
            catch (Exception error)
            {
                errorMessage = error.Message;
                return null;
            }
        }

        internal string[] TakeNotices()
        {
            return Json.Strings(Call("notices", Args()), "notices");
        }

        // Classifies an error raised in the add-in itself with the kernel's rule table (ui/hint).
        // Best effort for an error message: never starts the kernel, gives up after two seconds and
        // returns null when the kernel does not answer.
        internal static ErrorHint TryHint(string message)
        {
            try
            {
                ServiceClient client;
                lock (Gate) client = current;
                if (client == null) client = FromServiceFile();
                if (client == null) return null;
                using (var request = client.CreateRequest("ui/hint", Json.Send(Args("message", message ?? ""))))
                using (var response = Hinting.SendAsync(request).GetAwaiter().GetResult())
                {
                    if (!response.IsSuccessStatusCode) return null;
                    return ErrorHint.From(Json.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult()));
                }
            }
            catch (Exception) { return null; }
        }

        internal CommitHistory History(string document, string branch)
        {
            return CommitHistory.From(Call("history", Args("document", document, "branch", branch)));
        }

        internal CommitResult Commit(string document, string message, string author, string expectedHead, string expectedBranch = null)
        {
            var body = Args("document", document, "message", message, "author", author, "expectedHead", expectedHead);
            if (!String.IsNullOrEmpty(expectedBranch)) body["expectedBranch"] = expectedBranch;
            return CommitResult.From(Call("commit", body));
        }

        internal DiffSummary DiffSummary(string document, string revision = null, string currentSnapshot = null)
        {
            var body = Args("document", document);
            if (!String.IsNullOrEmpty(revision)) body["revision"] = revision;
            if (!String.IsNullOrEmpty(currentSnapshot)) body["currentSnapshot"] = currentSnapshot;
            return WordGit.DiffSummary.From(Call("version/diff-summary", body));
        }

        internal string PreviewVersion(string document, string revision, string author)
        {
            return Json.String(Call("version/preview", Args("document", document, "revision", revision, "author", author)), "file");
        }

        internal ExportResult ExportVersion(string document, string revision, string author)
        {
            return ExportResult.From(Call("version/export", Args("document", document, "revision", revision, "author", author)));
        }

        internal ComparePlan ComparePlan(string document, string basis, string other, string author, bool currentInMemory = true)
        {
            var body = other == null
                ? Args("document", document, "revision", basis, "currentInMemory", currentInMemory, "author", author)
                : Args("document", document, "revision", basis, "other", other, "author", author);
            return WordGit.ComparePlan.From(Call("version/compare", body));
        }

        internal ReplacementPlan RestoreVersion(string document, string revision, string author)
        {
            return ReplacementPlan.From(Call("version/restore", Args("document", document, "revision", revision, "author", author)));
        }

        internal string CreateBranch(string document, string name, string revision, string author)
        {
            return Json.String(Call("branch/create", Args("document", document, "name", name, "revision", revision, "author", author)), "message");
        }

        internal DeletableBranch[] DeletableBranches(string document)
        {
            return DeletableBranch.List(Call("branch/deletable", Args("document", document)));
        }

        internal string DeleteBranch(string document, string name, string author)
        {
            return Json.String(Call("branch/delete", Args("document", document, "name", name, "author", author)), "message");
        }

        internal string CreateTag(string document, string name, string revision)
        {
            return Json.String(Call("tag/create", Args("document", document, "name", name, "revision", revision)), "message");
        }

        internal string DeleteTag(string document, string name)
        {
            return Json.String(Call("tag/delete", Args("document", document, "name", name)), "message");
        }

        internal ReplacementPlan SwitchBranch(string document, string name, string message, string author)
        {
            var body = message == null
                ? Args("document", document, "name", name, "author", author)
                : Args("document", document, "name", name, "message", message, "author", author);
            return ReplacementPlan.From(Call("branch/switch", body));
        }

        internal MergePlan MergeContext(string document, string source, string basis = null)
        {
            var body = basis == null
                ? Args("document", document, "source", source)
                : Args("document", document, "source", source, "basis", basis);
            return MergePlan.From(Call("merge/context", body));
        }

        internal MergePlan MergeVersions(string document, string basis, string other, string author)
        {
            return MergePlan.From(Call("merge/versions", Args("document", document, "revision", basis, "other", other, "author", author)));
        }

        internal void RegisterMerge(string draft, PendingReview review)
        {
            var payload = new Dictionary<string, object>
            {
                { "original", review.Original }, { "head", review.Head }, { "branch", review.Branch },
                { "sourceBranch", review.SourceBranch }, { "sourceTip", review.SourceTip },
                { "applyToOriginal", review.ApplyToOriginal }, { "recordOnlyMerge", review.RecordOnlyMerge },
            };
            Call("merge/register", Args("draft", draft, "review", payload));
        }

        internal ReplacementPlan FinishMerge(string draft, string message, string author)
        {
            return ReplacementPlan.From(Call("merge/finish", Args("draft", draft, "message", message, "author", author)));
        }

        internal ImportReviewResult ImportReview(string document, string file, string basis, string branch, string reviewer,
            string expectedHead, string expectedBranch)
        {
            var body = Args("document", document, "file", file, "basis", basis, "branch", branch, "reviewer", reviewer,
                "archiveOnly", true, "expectedHead", expectedHead, "expectedBranch", expectedBranch);
            return ImportReviewResult.From(Call("review/import", body));
        }

        internal string LinkRemote(string document, string url, string branch, string operation)
        {
            return Json.String(CallLong("remote/link", Args("document", document, "url", url, "branch", branch, "operation", operation)), "message");
        }

        internal PullResult SyncRemote(RemoteSync kind, string document, string operation)
        {
            var endpoint = kind == RemoteSync.Push ? "remote/push" : kind == RemoteSync.Pull ? "remote/pull" : "remote/fetch";
            return PullResult.From(CallLong(endpoint, Args("document", document, "operation", operation)));
        }

        internal CloneResult CloneProject(string url, string branch, string folder, string operation)
        {
            return CloneResult.From(CallLong("project/clone", Args("url", url, "branch", branch, "folder", folder, "operation", operation)));
        }

        internal ProjectOverview ProjectStatus(string document, string folder)
        {
            var body = !String.IsNullOrEmpty(document) ? Args("document", document) : Args("folder", folder);
            return ProjectOverview.From(Json.Object(Call("project/status", body), "project"));
        }

        internal string ProjectCreate(string folder)
        {
            return Json.String(Call("project/create", Args("folder", folder)), "message");
        }

        internal string ProjectRelink(string folder, string id, string target)
        {
            return Json.String(Call("project/relink", Args("folder", folder, "id", id, "target", target)), "message");
        }

        // Fetch or push every document of a project, or receive the documents others added.
        internal string ProjectSync(ProjectAction action, string folder, string operation)
        {
            var endpoint = action == ProjectAction.Fetch ? "project/fetch" : action == ProjectAction.Push ? "project/push" : "project/receive";
            return Json.String(CallLong(endpoint, Args("folder", folder, "operation", operation)), "message");
        }

        internal WorkspaceListing WorkspaceList(string folder)
        {
            return WorkspaceListing.From(Call("workspace/list", Args("folder", folder)));
        }

        internal string WorkspaceCreateDoc(string folder, string name)
        {
            return Json.String(Call("workspace/create-doc", Args("folder", folder, "name", name)), "path");
        }

        internal string WorkspaceCreateFolder(string folder, string name)
        {
            return Json.String(Call("workspace/create-folder", Args("folder", folder, "name", name)), "path");
        }

        internal string WorkspaceDuplicate(string path)
        {
            return Json.String(Call("workspace/duplicate", Args("path", path)), "path");
        }

        internal string WorkspaceRename(string path, string newName, out string warning)
        {
            var result = Call("workspace/rename", Args("path", path, "newName", newName));
            warning = Json.String(result, "warning");
            return Json.String(result, "path");
        }

        internal void WorkspaceMigrateHistory(string from, string to)
        {
            Call("workspace/migrate-history", Args("from", from, "to", to));
        }

        internal void WorkspaceTrash(string path)
        {
            Call("workspace/trash", Args("path", path));
        }

        // Pairs the tracked changes of both sides of a collaboration pull and finds the conflicts.
        internal CollaborationPlan CollaborationPlan(CollaborationMark[] local, CollaborationMark[] remote, CollaborationMark[] comparison)
        {
            return WordGit.CollaborationPlan.From(Call("merge/collaboration", Args(
                "local", Marks(local), "remote", Marks(remote), "comparison", Marks(comparison))));
        }

        private static object[] Marks(CollaborationMark[] marks)
        {
            var result = new object[marks.Length];
            for (var index = 0; index < marks.Length; index++) result[index] = marks[index].ToJson();
            return result;
        }

        internal DataDirectoryResult ChangeDataDirectory(string directory)
        {
            return DataDirectoryResult.From(CallLong("settings/data-directory", Args("directory", directory)));
        }

        // Swaps in the file the kernel prepared and publishes the matching ref change in one step.
        internal string ApplyPlan(string plan)
        {
            var value = Call("plan/apply", Args("plan", plan));
            var message = Json.String(value, "message");
            return String.IsNullOrEmpty(message) ? UiText.VersionCurrentUpdated : message;
        }

        // A pending plan keeps the document lock; releasing it makes the next attempt possible.
        internal void CancelPlan(string plan)
        {
            if (String.IsNullOrEmpty(plan)) return;
            try { Call("plan/cancel", Args("plan", plan)); }
            catch (ServiceException) { }
            catch (InvalidOperationException) { }
        }

        internal Dictionary<string, object> Call(string endpoint, IDictionary<string, object> body)
        {
            return Send(endpoint, body, Http);
        }

        private Dictionary<string, object> CallLong(string endpoint, IDictionary<string, object> body)
        {
            return Send(endpoint, body, LongRunning);
        }

        private Dictionary<string, object> Send(string endpoint, IDictionary<string, object> body, HttpClient transport)
        {
            var payload = Json.Send(body);
            var client = Connect();
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    return client.CallOnce(endpoint, payload, transport);
                }
                catch (ServiceException error)
                {
                    if (error.IsCancelled) throw new OperationCanceledException(error.Message, error);
                    if (attempt == 0 && error.Retryable) { client = client.Refresh(); continue; }
                    throw;
                }
                catch (HttpRequestException)
                {
                    if (attempt == 0) { client = client.Refresh(); continue; }
                    throw Diagnostics.MarkKernelUnreachable(new ServiceException(UiText.ServiceUnreachableRetry, "io"));
                }
                catch (TaskCanceledException)
                {
                    // Never retry after a client-side timeout: the kernel may still be running the first request.
                    throw Diagnostics.MarkKernelUnreachable(new ServiceException(UiText.ServiceTimeout, "timeout"));
                }
            }
            throw Diagnostics.MarkKernelUnreachable(new ServiceException(UiText.ServiceUnreachable, "io"));
        }

        // Best effort: the operation reports the cancellation in its own response.
        internal void CancelOperation(string operation)
        {
            if (String.IsNullOrEmpty(operation)) return;
            using (var request = CreateRequest("cancel", Json.Send(Args("operation", operation))))
            using (var response = Quick.SendAsync(request).GetAwaiter().GetResult())
            {
                response.EnsureSuccessStatusCode();
            }
        }

        private Dictionary<string, object> CallOnce(string endpoint, string payload, HttpClient transport = null)
        {
            var http = transport ?? Http;
            using (var request = CreateRequest(endpoint, payload))
            using (var response = http.SendAsync(request).GetAwaiter().GetResult())
            {
                var text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                Dictionary<string, object> parsed = null;
                try { parsed = Json.Parse(text); }
                catch (InvalidOperationException) { parsed = null; }
                if (!response.IsSuccessStatusCode)
                {
                    if (response.StatusCode == HttpStatusCode.NotFound && parsed == null && HasServiceVersionMismatch())
                        throw new ServiceException(UiText.ServiceVersionMismatch, "version");
                    if (parsed == null)
                        throw new ServiceException(UiText.Format(UiText.ServiceStatusError, (int)response.StatusCode), null,
                            response.StatusCode == HttpStatusCode.Unauthorized);
                    throw ServiceException.FromResponse(parsed, (int)response.StatusCode);
                }
                if (parsed == null) throw new ServiceException(UiText.ServiceBadData, "io");
                return parsed;
            }
        }

        private HttpRequestMessage CreateRequest(string endpoint, string payload = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, address + "/api/v1/" + endpoint);
            request.Headers.Add("x-wordgit-token", token);
            if (payload != null) request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            return request;
        }

        private ServiceClient Refresh()
        {
            lock (Gate)
            {
                if (current != null && current != this) return current;
                current = null;
                current = Discover(port);
                return current;
            }
        }

        private static ServiceClient Discover(int port = DefaultPort)
        {
            var running = FromServiceFile();
            if (running != null) return running;
            Start(port);
            var started = WaitForStartup();
            if (started != null) return started;
            throw Diagnostics.MarkKernelUnreachable(new InvalidOperationException(UiText.ServiceNotRunning));
        }

        private static bool HasServiceVersionMismatch()
        {
            try
            {
                if (!File.Exists(ServiceFile)) return false;
                var info = Json.Parse(File.ReadAllText(ServiceFile));
                var running = Json.String(info, "version");
                var assembly = typeof(ServiceClient).Assembly.GetName().Version;
                if (String.IsNullOrEmpty(running) || assembly == null) return false;
                var expected = String.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}", assembly.Major, assembly.Minor, assembly.Build);
                return !String.Equals(running.Trim(), expected, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        private static ServiceClient FromServiceFile()
        {
            try
            {
                if (!File.Exists(ServiceFile)) return null;
                var info = Json.Parse(File.ReadAllText(ServiceFile));
                var port = Json.Int(info, "port");
                var token = Json.String(info, "token");
                if (port <= 0 || port > UInt16.MaxValue || String.IsNullOrEmpty(token)) return null;
                var client = new ServiceClient(port, token);
                return client.IsReady() ? client : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        private static void Start(int port)
        {
            var executable = ExecutablePath();
            if (executable == null) return;
            try
            {
                var info = new ProcessStartInfo(executable, "serve --port " + port.ToString(CultureInfo.InvariantCulture));
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.WindowStyle = ProcessWindowStyle.Hidden;
                info.WorkingDirectory = Path.GetDirectoryName(executable);
                Process.Start(info);
            }
            catch (System.ComponentModel.Win32Exception) { }
            catch (InvalidOperationException) { }
        }

        private static string ExecutablePath()
        {
            var configured = Environment.GetEnvironmentVariable("WORDGIT_SERVICE_EXE");
            if (!String.IsNullOrEmpty(configured) && File.Exists(configured)) return configured;
            // The COM add-in is loaded into Word's application domain, whose base is the host.
            var assemblyDirectory = Path.GetDirectoryName(typeof(ServiceClient).Assembly.Location);
            if (!String.IsNullOrEmpty(assemblyDirectory))
            {
                var alongside = Path.Combine(assemblyDirectory, "wordgit.exe");
                if (File.Exists(alongside)) return alongside;
            }

            var installed = Path.Combine(DefaultRoot, "app", "wordgit.exe");
            if (File.Exists(installed)) return installed;
            var local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "wordgit.exe");
            return File.Exists(local) ? local : null;
        }

        private static ServiceClient WaitForStartup()
        {
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(120);
                var client = FromServiceFile();
                if (client != null) return client;
            }
            return null;
        }

        private bool IsReady()
        {
            try
            {
                // The public ping succeeds even when service.json still contains the previous token.
                using (var request = CreateRequest("info"))
                using (var response = Quick.SendAsync(request).GetAwaiter().GetResult())
                {
                    if (!response.IsSuccessStatusCode) return false;
                    var text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    var info = Json.Parse(text);
                    if (!Json.Bool(info, "ok")) return false;
                    if (Json.Int(info, "api") != 1)
                        throw new ServiceException(UiText.ServiceVersionMismatch, "version");
                    return true;
                }
            }
            catch (HttpRequestException) { return false; }
            catch (TaskCanceledException) { return false; }
            catch (InvalidOperationException) { return false; }
        }
    }
}
