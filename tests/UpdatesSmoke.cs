using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace WordGit
{
    internal static class UpdatesSmoke
    {
        private static string Release(string tag, bool draft = false, bool prerelease = false, string asset = null)
        {
            return new JavaScriptSerializer().Serialize(new { tag_name = tag, draft = draft, prerelease = prerelease,
                html_url = "https://example.invalid/untrusted-link", body = "更新日志",
                assets = new[] { new { name = asset, state = "uploaded", browser_download_url = "https://example.invalid/untrusted-link" } } });
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static int Main(string[] args)
        {
            try
            {
                if (args.Length == 1 && args[0] == "--live")
                {
                    var result = UpdateChecker.CheckAsync(AppInfo.DisplayVersion, false, CancellationToken.None).GetAwaiter().GetResult();
                    Console.WriteLine(result.State + ": " + result.Message);
                    return result.State == UpdateState.Unavailable ? 1 : 0;
                }
                Run().GetAwaiter().GetResult();
                VerifyInstallerDownloadAndSha256().GetAwaiter().GetResult();
                VerifyAiAndDiagnostics().GetAwaiter().GetResult();
                Console.WriteLine("PASS: stable and Beta ordering, trusted download & SHA-256 verification, malformed/draft releases, HTTP failures, cancellation, AI connection test & commit assistant, OneDrive detection, and diagnostics.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }

        private static async Task Run()
        {
            const string current = "0.12.0";
            Func<string[], string> list = items => "[" + String.Join(",", items) + "]";
            var setup = "WordGit-0.12.1-beta.10-Setup.exe";
            var releases = list(new[] { Release("v0.12.1-beta.2", prerelease: true),
                Release("v0.12.1-beta.10", asset: setup),
                Release("v0.12.3", draft: true), Release("0.12.0") });
            Require(UpdateChecker.Parse(releases, current, false).State == UpdateState.Current, "Beta was offered to stable users");
            var beta = UpdateChecker.Parse(releases, "0.12.1-beta.2", true);
            Require(beta.State == UpdateState.Available && beta.Version == "0.12.1-beta.10", "Beta ordering is lexical");
            Require(beta.Notes == "更新日志" && beta.DownloadUrl == AppInfo.ReleasesUrl + "/download/v0.12.1-beta.10/" + setup &&
                AppInfo.IsAllowed(beta.DownloadUrl), "Update did not use its trusted installer and notes");
            Require(!AppInfo.IsAllowed("https://example.invalid/") &&
                !AppInfo.IsAllowed(AppInfo.ReleasesUrl + "/download/v0.12.1-beta.10/setup.exe?url=other"),
                "Untrusted download was accepted");
            Require(UpdateChecker.Parse(list(new[] { Release("v0.12.1") }), "0.12.1-beta.11", true).State == UpdateState.Available,
                "Stable should supersede its own beta");
            Require(UpdateChecker.Parse(releases, "0.12.1-beta.11", true).State == UpdateState.LocalNewer, "Newer local beta would downgrade");
            Require(!UpdatePreferences.AtOrBelowIgnoredVersion(ReleaseVersion.Parse("0.12.1-beta.10"), ""),
                "A version without an explicit choice was suppressed");
            Require(UpdatePreferences.AtOrBelowIgnoredVersion(ReleaseVersion.Parse("0.12.1-beta.2"), "0.12.1-beta.10") &&
                UpdatePreferences.AtOrBelowIgnoredVersion(ReleaseVersion.Parse("0.12.1-beta.10"), "0.12.1-beta.10"),
                "Ignored and older releases should stay quiet");
            Require(!UpdatePreferences.AtOrBelowIgnoredVersion(ReleaseVersion.Parse("0.12.1"), "0.12.1-beta.10"),
                "A new stable release should follow an ignored Beta");
            Require(UpdateChecker.Parse(list(new[] { Release("v0.12.1", prerelease: true) }), current, true).State == UpdateState.NoRelease,
                "Numeric preview was offered as a regular release");
            foreach (var json in new[] { "{", "null", "{}", "[{}]", "[null]" })
                Require(UpdateChecker.Parse(json, current, false).State == UpdateState.Unavailable, "Malformed result reported as current");
            foreach (var status in new[] { 200, 404, 403, 429, 500 })
            using (var handler = new StubHandler { Code = status })
            using (var client = new HttpClient(handler))
            {
                var result = await UpdateChecker.CheckAsync(current, false, client, CancellationToken.None);
                var expected = status == 200 ? UpdateState.Available : status == 404 ? UpdateState.NoRelease :
                    status == 403 || status == 429 ? UpdateState.RateLimited : UpdateState.Unavailable;
                Require(result.State == expected && handler.ExpectedRequest, "Wrong status or unexpected request destination");
            }
            foreach (var failure in new[] { 1, 2 })
            using (var handler = new StubHandler { Failure = failure })
            using (var client = new HttpClient(handler))
                Require((await UpdateChecker.CheckAsync(current, false, client, CancellationToken.None)).State == UpdateState.Unavailable, "Network failure escaped");
            using (var client = new HttpClient(new PublicReleaseHandler()))
            {
                var stable = await UpdateChecker.CheckAsync(current, false, client, CancellationToken.None);
                Require(stable.Version == "0.13.0" && stable.Notes == "• 修复 & 优化" &&
                    stable.DownloadUrl == AppInfo.ReleasesUrl + "/download/v0.13.0/WordGit-0.13.0-Setup.exe",
                    "Rate-limited stable check did not display Atom notes and a verified installer");
                var candidate = await UpdateChecker.CheckAsync(current, true, client, CancellationToken.None);
                Require(candidate.Version == "0.14.1-beta.2" && candidate.DownloadUrl == AppInfo.ReleasesUrl + "/tag/v0.14.1-beta.2",
                    "Unknown download redirect should leave the Beta release page available");
            }
            using (var cancellation = new CancellationTokenSource())
            using (var client = new HttpClient(new StubHandler()))
            {
                cancellation.Cancel();
                var cancelled = false;
                try { await UpdateChecker.CheckAsync(current, false, client, cancellation.Token); }
                catch (OperationCanceledException) { cancelled = true; }
                Require(cancelled, "Closing update window does not cancel the request");
            }
        }

        private static async Task VerifyInstallerDownloadAndSha256()
        {
            var payload = new byte[4096];
            payload[0] = (byte)'M';
            payload[1] = (byte)'Z';
            for (var i = 2; i < payload.Length; i++) payload[i] = (byte)(i % 251);
            string expectedHash;
            using (var sha = SHA256.Create())
                expectedHash = BitConverter.ToString(sha.ComputeHash(payload)).Replace("-", "").ToLowerInvariant();

            var sumsText = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  other.zip\n" +
                expectedHash + " *WordGit-0.14.1-Setup.exe\n";
            Require(UpdateChecker.ParseExpectedSha256(sumsText, "WordGit-0.14.1-Setup.exe") == expectedHash,
                "ParseExpectedSha256 failed to match *filename format");
            Require(UpdateChecker.ParseExpectedSha256(sumsText, "missing.exe") == null,
                "ParseExpectedSha256 returned a hash for an unknown file");
            Require(UpdateChecker.IsDirectInstallerUrl(AppInfo.ReleasesUrl + "/download/v0.14.1/WordGit-0.14.1-Setup.exe") &&
                !UpdateChecker.IsDirectInstallerUrl(AppInfo.ReleasesUrl + "/tag/v0.14.1"),
                "IsDirectInstallerUrl misclassified release links");
            Require(UpdateChecker.IsTrustedDownloadHost(new Uri("https://release-assets.githubusercontent.com/file")) &&
                !UpdateChecker.IsTrustedDownloadHost(new Uri("https://evil.invalid/file")),
                "IsTrustedDownloadHost failed to filter hosts");

            var downloadUrl = AppInfo.ReleasesUrl + "/download/v0.14.1/WordGit-0.14.1-Setup.exe";
            var tempRoot = Path.Combine(Path.GetTempPath(), "wordgit-dl-smoke-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                var progressHits = 0;
                var okHandler = new InstallerDownloadHandler(payload, sumsText, "https://release-assets.githubusercontent.com/WordGit-0.14.1-Setup.exe");
                using (var client = new HttpClient(okHandler))
                {
                    var progress = new SyncProgress(p => progressHits++);
                    var result = await UpdateChecker.DownloadInstallerAsync(downloadUrl, "0.14.1", progress, client, tempRoot, CancellationToken.None);
                    Require(result != null && result.VerifiedSha256 && result.Sha256 == expectedHash &&
                        File.Exists(result.FilePath) && progressHits > 0,
                        "Verified installer download did not succeed or report progress");
                }

                // Tampered SHA256SUMS.txt must fail verification and leave no installer behind.
                var badSums = new string('0', 64) + "  WordGit-0.14.1-Setup.exe\n";
                var badHandler = new InstallerDownloadHandler(payload, badSums, "https://release-assets.githubusercontent.com/WordGit-0.14.1-Setup.exe");
                var badDir = Path.Combine(tempRoot, "bad-sha");
                using (var client = new HttpClient(badHandler))
                {
                    var failed = false;
                    try { await UpdateChecker.DownloadInstallerAsync(downloadUrl, "0.14.1", null, client, badDir, CancellationToken.None); }
                    catch (InvalidOperationException error) { failed = error.Message.Contains("SHA-256"); }
                    Require(failed, "SHA-256 mismatch did not reject tampered installer");
                    Require(!File.Exists(Path.Combine(badDir, "WordGit-0.14.1-Setup.exe")),
                        "Tampered installer file was not cleaned up");
                }

                // Untrusted redirect host must be rejected.
                var evilHandler = new InstallerDownloadHandler(payload, sumsText, "https://evil.invalid/WordGit-0.14.1-Setup.exe");
                using (var client = new HttpClient(evilHandler))
                {
                    var blocked = false;
                    try { await UpdateChecker.DownloadInstallerAsync(downloadUrl, "0.14.1", null, client, Path.Combine(tempRoot, "evil"), CancellationToken.None); }
                    catch (InvalidOperationException) { blocked = true; }
                    Require(blocked, "Untrusted redirect host was allowed during installer download");
                }

                // WORDGIT_TEMP override and unwritable-path fallback for corporate PCs.
                var prevWgTemp = Environment.GetEnvironmentVariable("WORDGIT_TEMP");
                try
                {
                    var customUpdateTemp = Path.Combine(tempRoot, "custom-wg-temp");
                    Environment.SetEnvironmentVariable("WORDGIT_TEMP", customUpdateTemp);
                    var resolvedDir = UpdateChecker.ResolveDownloadDirectory(null);
                    Require(String.Equals(resolvedDir, Path.GetFullPath(Path.Combine(customUpdateTemp, "WordGit-Update")), StringComparison.OrdinalIgnoreCase),
                        "UpdateChecker did not honor WORDGIT_TEMP override");
                    var blockedTempFile = Path.Combine(tempRoot, "blocked-wg-temp");
                    File.WriteAllText(blockedTempFile, "locked");
                    Environment.SetEnvironmentVariable("WORDGIT_TEMP", blockedTempFile);
                    var fallbackDir = UpdateChecker.ResolveDownloadDirectory(null);
                    Require(!String.IsNullOrEmpty(fallbackDir) && Directory.Exists(fallbackDir) &&
                        !fallbackDir.StartsWith(blockedTempFile, StringComparison.OrdinalIgnoreCase),
                        "UpdateChecker did not fall back when WORDGIT_TEMP was unwritable");
                }
                finally
                {
                    Environment.SetEnvironmentVariable("WORDGIT_TEMP", prevWgTemp);
                }
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        }

        private sealed class SyncProgress : IProgress<UpdateDownloadProgress>
        {
            private readonly Action<UpdateDownloadProgress> report;
            internal SyncProgress(Action<UpdateDownloadProgress> report) { this.report = report; }
            public void Report(UpdateDownloadProgress value) { report(value); }
        }

        private sealed class InstallerDownloadHandler : HttpMessageHandler
        {
            private readonly byte[] payload;
            private readonly string sums;
            private readonly string redirectTarget;

            internal InstallerDownloadHandler(byte[] payload, string sums, string redirectTarget)
            {
                this.payload = payload;
                this.sums = sums;
                this.redirectTarget = redirectTarget;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
            {
                var url = request.RequestUri.AbsoluteUri;
                if (url.EndsWith("/SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sums, Encoding.UTF8) });
                if (url == AppInfo.ReleasesUrl + "/download/v0.14.1/WordGit-0.14.1-Setup.exe")
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                    redirect.Headers.Location = new Uri(redirectTarget);
                    return Task.FromResult(redirect);
                }
                if (url == redirectTarget)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
        }

        private static async Task VerifyAiAndDiagnostics()
        {
            // DPAPI secret round-trip
            var secret = "sk-test-secret-key-1234567890";
            var cipher = AiCommitSettings.ProtectSecret(secret);
            Require(!String.IsNullOrEmpty(cipher) && cipher != secret, "DPAPI did not encrypt the API key");
            Require(AiCommitSettings.UnprotectSecret(cipher) == secret, "DPAPI round-trip failed");
            Require(AiCommitSettings.CheckLocalEndpoint("http://localhost:11434/v1") &&
                AiCommitSettings.CheckLocalEndpoint("http://127.0.0.1:1234/v1") &&
                !AiCommitSettings.CheckLocalEndpoint("https://api.deepseek.com/v1"), "Local endpoint detection failed");

            Require(CommitAssistant.ResolveChatEndpoint("https://api.deepseek.com/v1/") == "https://api.deepseek.com/v1/chat/completions",
                "Base URL endpoint resolution failed");
            Require(CommitAssistant.ResolveChatEndpoint("https://api.openai.com/v1/chat/completions") == "https://api.openai.com/v1/chat/completions",
                "Full chat/completions URL was double-appended");

            // Reasoning tag, markdown fence & prefix stripping
            var parsed = CommitAssistant.ParseSuggestion(
                "<think>分析改动...</think>\n```markdown\n标题：「更新实验方法与结果」\n\n- 补充试件参数\n- 新增图 3 对比曲线\n```", false);
            Require(parsed.Subject == "「更新实验方法与结果」" && parsed.Body.Contains("- 补充试件参数"),
                "AI suggestion parser failed to clean reasoning tags or fences");
            var concise = CommitAssistant.ParseSuggestion("提交标题：\"优化结论表述\"\n\n- 额外行", true);
            Require(concise.Subject == "优化结论表述" && concise.Body == "", "Concise mode kept extra body lines");

            // DiffSummary deserialization
            var diffJson = Json.Parse("{\"hasHead\":true,\"unchanged\":false,\"formatOnly\":false,\"addedParagraphs\":2,\"removedParagraphs\":1,\"modifiedParagraphs\":1,\"mediaAdded\":1,\"changedSections\":[\"2 实验方法\"],\"diffText\":\"+ 新增段\",\"suggestedSubject\":\"更新「2 实验方法」\",\"suggestedBody\":\"- 变更概览：修改 1 段，新增 2 段\"}");
            var diff = DiffSummary.From(diffJson);
            Require(diff.HasHead && diff.AddedParagraphs == 2 && diff.ChangedSections.Length == 1 && diff.ChangedSections[0] == "2 实验方法",
                "DiffSummary JSON parsing failed");

            // OperationProgress deserialization
            var activeProgress = OperationProgress.From(Json.Parse("{\"active\":true,\"phase\":\"downloading\",\"percent\":42,\"host\":\"mirrors.huaweicloud.com\",\"message\":\"正在下载 42%\"}"));
            Require(activeProgress != null && activeProgress.Active && activeProgress.Percent == 42 && activeProgress.Host == "mirrors.huaweicloud.com" && activeProgress.Message == "正在下载 42%",
                "OperationProgress active parsing failed");
            var idleProgress = OperationProgress.From(Json.Parse("{\"active\":false}"));
            Require(idleProgress != null && !idleProgress.Active && idleProgress.Percent == -1,
                "OperationProgress idle parsing failed");

            // Offline local rule-based fallback when AI is unconfigured
            var local = await CommitAssistant.GenerateAsync(diff, "论文.docx", new AiCommitSettings(), null, CancellationToken.None);
            Require(!local.UsedAi && local.Subject == "更新「2 实验方法」" && local.Body.Contains("变更概览"),
                "Offline fallback did not use local diff summary");

            // Stubbed OpenAI-compatible HTTP call (remote with Bearer key + local Ollama without key)
            var aiHandler = new StubAiHandler();
            using (var http = new HttpClient(aiHandler))
            {
                var remoteCfg = new AiCommitSettings { BaseUrl = "https://api.deepseek.com/v1", Model = "deepseek-chat", ApiKey = secret, Style = "detailed", Language = "en", ExtraPrompt = "Mention table numbers." };
                var aiResult = await CommitAssistant.GenerateAsync(diff, "论文.docx", remoteCfg, http, CancellationToken.None);
                Require(aiResult.UsedAi && aiResult.Subject == "更新实验方法并补充配图" && aiResult.Body.Contains("- 完善实验步骤") &&
                    aiHandler.SawBearer && aiHandler.LastEndpoint == "https://api.deepseek.com/v1/chat/completions" &&
                    aiHandler.LastRequestBody.Contains("Mention table numbers.") &&
                    aiHandler.LastRequestBody.Contains(UiText.AiPromptLangEn),
                    "Remote OpenAI-compatible request/response failed");

                var ollamaCfg = new AiCommitSettings { BaseUrl = "http://localhost:11434/v1", Model = "qwen2.5:7b", ApiKey = "", Style = "concise" };
                var ollamaResult = await CommitAssistant.GenerateAsync(diff, "论文.docx", ollamaCfg, http, CancellationToken.None);
                Require(ollamaResult.UsedAi && !aiHandler.SawBearer && ollamaResult.Body == "",
                    "Local Ollama call unexpectedly sent an Authorization header or kept body in concise mode");

                // Initial commit must always title as "文档初始化" and keep document summary in Body.
                var initialDiff = new DiffSummary { HasHead = false, DiffText = "[首次提交 / 初始版本]\n正文节选：\n实验方案初稿", SuggestedSubject = "文档初始化", SuggestedBody = "- 内容概要：实验方案初稿" };
                var initialLocal = await CommitAssistant.GenerateAsync(initialDiff, "论文.docx", new AiCommitSettings(), null, CancellationToken.None);
                Require(initialLocal.Subject == "文档初始化" && initialLocal.Body.Contains("实验方案初稿"),
                    "Initial offline commit did not use 文档初始化 and document summary");
                var initialAi = await CommitAssistant.GenerateAsync(initialDiff, "论文.docx", ollamaCfg, http, CancellationToken.None);
                Require(initialAi.Subject == "文档初始化" && initialAi.Body.Contains("- 完善实验步骤"),
                    "Initial AI commit did not enforce 文档初始化 title with content summary");

                aiHandler.ReturnError = true;
                var failedMessage = "";
                try { await CommitAssistant.GenerateAsync(diff, "论文.docx", remoteCfg, http, CancellationToken.None); }
                catch (InvalidOperationException error) { failedMessage = error.Message; }
                Require(failedMessage.Contains("Invalid API key"), "API error message was not extracted");

                // AI connection probe (200 OK, 401 unauthorized, 404 bad model)
                aiHandler.ReturnError = false;
                aiHandler.ErrorStatus = HttpStatusCode.Unauthorized;
                var okProbe = await CommitAssistant.TestConnectionAsync(remoteCfg, http, CancellationToken.None);
                Require(okProbe.Contains("连接成功") && okProbe.Contains("ms") && okProbe.Contains("deepseek-chat"),
                    "AI connection probe did not return latency and model summary: " + okProbe);

                aiHandler.ReturnError = true;
                aiHandler.ErrorStatus = HttpStatusCode.Unauthorized;
                var authError = "";
                try { await CommitAssistant.TestConnectionAsync(remoteCfg, http, CancellationToken.None); }
                catch (InvalidOperationException error) { authError = error.Message; }
                Require(authError.Contains("API Key") && authError.Contains("401"), "401 connection test error was not actionable: " + authError);

                aiHandler.ErrorStatus = HttpStatusCode.NotFound;
                var notFoundError = "";
                try { await CommitAssistant.TestConnectionAsync(remoteCfg, http, CancellationToken.None); }
                catch (InvalidOperationException error) { notFoundError = error.Message; }
                Require(notFoundError.Contains("404"), "404 connection test error was not actionable: " + notFoundError);
            }

            // OneDrive path detection (matches Windows OneDrive* environment variables)
            var savedOneDrive = Environment.GetEnvironmentVariable("OneDriveCommercial");
            try
            {
                Environment.SetEnvironmentVariable("OneDriveCommercial", @"C:\Users\alice\OneDrive - Example");
                Require(WordDocuments.IsInOneDrive(@"C:\Users\alice\OneDrive - Example\paper.docx") &&
                    !WordDocuments.IsInOneDrive(@"D:\Papers\thesis.docx"),
                    "WordDocuments.IsInOneDrive misclassified paths");
            }
            finally { Environment.SetEnvironmentVariable("OneDriveCommercial", savedOneDrive); }

            // Diagnostics secret scrubbing & actionable hints
            var rawLog = "Authorization: Bearer abcdef1234567890 x-wordgit-token: tok999999 key=sk-1234567890abcdef https://alice:pass123@example.com/repo.git";
            var scrubbed = Diagnostics.ScrubSecrets(rawLog);
            Require(!scrubbed.Contains("abcdef1234567890") && !scrubbed.Contains("tok999999") &&
                !scrubbed.Contains("sk-1234567890abcdef") && !scrubbed.Contains("pass123"),
                "Diagnostics secret scrubber leaked a sensitive token: " + scrubbed);
            // Error hints come from the kernel: a kernel error carries code and hint, an add-in error is
            // classified by ui/hint (stubbed here with its JSON answer), and only "kernel unreachable"
            // keeps a local hint.
            var asked = new System.Collections.Generic.List<string>();
            var previousSource = Diagnostics.HintSource;
            Diagnostics.HintSource = message =>
            {
                asked.Add(message);
                return ErrorHint.From(Json.Parse("{ \"code\": \"file_locked\", \"hint\": \"内核给出的占用建议。\" }"));
            };
            try
            {
                var kernelError = ServiceException.FromResponse(Json.Parse(
                    "{ \"error\": \"推送被拒绝。\", \"kind\": \"invalid\", \"code\": \"push_rejected\", \"hint\": \"内核给出的推送建议。\" }"), 400);
                Require(kernelError.Code == "push_rejected" && kernelError.Kind == "invalid", "Kernel error code was not read");
                var advice = Environment.NewLine + Environment.NewLine + "排查建议：内核给出的推送建议。";
                Require(Diagnostics.FormatUserError(kernelError) == "推送被拒绝。" + advice, "Kernel hint was not appended verbatim");
                Require(Diagnostics.FormatUserError(new InvalidOperationException("外层", kernelError)) == "外层" + advice,
                    "Kernel hint of a wrapped error did not reach the message");
                var noHint = ServiceException.FromResponse(Json.Parse("{ \"error\": \"请选择两个版本。\", \"kind\": \"invalid\", \"code\": \"invalid\", \"hint\": null }"), 400);
                Require(Diagnostics.FormatUserError(noHint) == "请选择两个版本。" && asked.Count == 0, "A kernel error without hint must not be classified again");

                var hintText = Diagnostics.FormatUserError(new System.IO.IOException("文件正由另一进程使用，无法替换。"));
                Require(hintText.EndsWith("排查建议：内核给出的占用建议。") && asked.Count == 1 &&
                    asked[0].StartsWith("System.IO.IOException: 文件正由另一进程使用"), "Client error was not classified by ui/hint: " + hintText);

                var unreachable = Diagnostics.FormatUserError(Diagnostics.MarkKernelUnreachable(
                    new ServiceException("无法连接 WordGit 内核，请重新打开编辑器后再试。", "io")));
                Require(unreachable.EndsWith("排查建议：" + Diagnostics.KernelUnreachableHint) && asked.Count == 1,
                    "Kernel-unreachable hint must stay local");
                Require(Diagnostics.FormatUserError(new InvalidOperationException("外层",
                    Diagnostics.MarkKernelUnreachable(new InvalidOperationException("内核没有运行。")))).EndsWith(Diagnostics.KernelUnreachableHint) &&
                    asked.Count == 1, "A wrapped kernel-unreachable error must keep the local hint");

                Diagnostics.HintSource = message => null;
                Require(Diagnostics.FormatUserError(new InvalidOperationException("没有内核应答。")) == "没有内核应答。",
                    "An unanswered ui/hint must leave the message alone");
            }
            finally { Diagnostics.HintSource = previousSource; }

            // Settings model, theme preference, docs URL allowlist, and storage stats parsing.
            var parsedSettings = AppSettings.From(Json.Parse(
                "{\"language\":\"en\",\"theme\":\"dark\",\"effectiveLanguage\":\"en\",\"languages\":[\"zh-CN\",\"en\"]," +
                "\"author\":{\"name\":\"Alice\",\"email\":\"a@b.com\"},\"reminder\":{\"enabled\":true,\"minutes\":45,\"minMinutes\":5,\"maxMinutes\":1440}," +
                "\"updates\":{\"beta\":true,\"autoCheck\":false}," +
                "\"ai\":{\"baseUrl\":\"https://api.deepseek.com/v1\",\"model\":\"deepseek-chat\",\"style\":\"concise\",\"language\":\"en\",\"extraPrompt\":\"Keep brief\",\"hasApiKey\":true}}"));
            Require(parsedSettings.Theme == "dark" && !parsedSettings.AutoCheckUpdates && parsedSettings.BetaUpdates &&
                parsedSettings.AiLanguage == "en" && parsedSettings.AiExtraPrompt == "Keep brief",
                "AppSettings.From did not parse theme, autoCheck, or AI prompt fields");
            var stats = StorageStats.From(Json.Parse("{\"dataDirectory\":\"C:\\\\wg\",\"repositoriesBytes\":2048,\"repositoriesCount\":2,\"sessionsBytes\":512,\"sessionsCount\":1,\"logsBytes\":128,\"logsCount\":1,\"totalBytes\":2688,\"summary\":\"历史仓库：2.0 KB\"}"));
            Require(stats.RepositoriesCount == 2 && stats.TotalBytes == 2688 && stats.Summary.Contains("2.0 KB"),
                "StorageStats.From failed to parse kernel response");
            var cleaned = CacheCleanResult.From(Json.Parse("{\"removedCount\":3,\"message\":\"已清理 3 个临时缓存\",\"stats\":{\"totalBytes\":1024}}"));
            Require(cleaned.RemovedCount == 3 && cleaned.Stats != null && cleaned.Stats.TotalBytes == 1024,
                "CacheCleanResult.From failed to parse kernel response");
            Require(AppInfo.IsAllowed(AppInfo.DocsUrlZh) && AppInfo.IsAllowed(AppInfo.DocsUrlEn),
                "DocsUrl must be allowed by AppInfo.IsAllowed");
            var savedOverride = PaneTheme.Override;
            var savedPref = PaneTheme.Preference;
            try
            {
                PaneTheme.Override = null;
                PaneTheme.Preference = "dark";
                Require(PaneTheme.Current().IsDark, "PaneTheme.Preference=dark did not select Dark theme");
                PaneTheme.Preference = "light";
                Require(!PaneTheme.Current().IsDark, "PaneTheme.Preference=light did not select Light theme");
            }
            finally
            {
                PaneTheme.Preference = savedPref;
                PaneTheme.Override = savedOverride;
            }
        }

        private sealed class StubAiHandler : HttpMessageHandler
        {
            internal bool SawBearer;
            internal string LastEndpoint;
            internal string LastRequestBody = "";
            internal bool ReturnError;
            internal HttpStatusCode ErrorStatus = HttpStatusCode.Unauthorized;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();
                LastEndpoint = request.RequestUri.AbsoluteUri;
                SawBearer = request.Headers.Authorization != null && request.Headers.Authorization.Scheme == "Bearer";
                LastRequestBody = request.Content == null ? "" : await request.Content.ReadAsStringAsync();
                if (ReturnError)
                {
                    return new HttpResponseMessage(ErrorStatus)
                    {
                        Content = new StringContent("{\"error\":{\"message\":\"Invalid API key\"}}")
                    };
                }
                var payload = "{\"choices\":[{\"message\":{\"content\":\"更新实验方法并补充配图\\n\\n- 完善实验步骤\\n- 新增实验结果图\"}}]}";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload) };
            }
        }

        private sealed class StubHandler : HttpMessageHandler
        {
            internal int Code = 200, Failure;
            internal bool ExpectedRequest;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();
                if (request.RequestUri.AbsoluteUri != AppInfo.ReleasesApi)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                ExpectedRequest = request.Method == HttpMethod.Get && request.RequestUri.AbsoluteUri == AppInfo.ReleasesApi &&
                    request.Headers.UserAgent.ToString().StartsWith("WordGit/") && request.Headers.Authorization == null;
                if (Failure == 1) throw new HttpRequestException("offline");
                if (Failure == 2) throw new TaskCanceledException("timeout");
                return Task.FromResult(new HttpResponseMessage((HttpStatusCode)Code) { Content = new StringContent("[" + Release("v0.12.1") + "]") });
            }
        }

        private sealed class PublicReleaseHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
            {
                var url = request.RequestUri.AbsoluteUri;
                HttpResponseMessage response;
                if (url == AppInfo.ReleasesApi)
                    response = new HttpResponseMessage(HttpStatusCode.Forbidden);
                else if (url == AppInfo.ReleasesUrl + "/latest")
                    response = Redirect(AppInfo.ReleasesUrl + "/tag/v0.13.0");
                else if (url == AppInfo.ReleasesUrl + ".atom")
                {
                    response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                        "<feed xmlns=\"http://www.w3.org/2005/Atom\">" +
                        Entry("v0.13.0", "<ul><li>修复 &amp; 优化</li></ul>") +
                        Entry("v0.14.0", "<p>数值版本的预览稿</p>") +
                        Entry("v0.14.1-beta.2", "<p>Beta 日志</p>") + "</feed>") };
                }
                else if (request.Method == HttpMethod.Head && url == AppInfo.ReleasesUrl + "/download/v0.13.0/WordGit-0.13.0-Setup.exe")
                    response = Redirect("https://release-assets.githubusercontent.com/verified-installer");
                else if (request.Method == HttpMethod.Head && url == AppInfo.ReleasesUrl + "/download/v0.14.1-beta.2/WordGit-0.14.1-beta.2-Setup.exe")
                    response = Redirect("https://example.invalid/untrusted-installer");
                else throw new InvalidOperationException("Unexpected update request: " + url);
                return Task.FromResult(response);
            }

            private static string Entry(string tag, string notes)
            {
                return "<entry><link href=\"" + AppInfo.ReleasesUrl + "/tag/" + tag +
                    "\"/><content type=\"html\"><![CDATA[" + notes + "]]></content></entry>";
            }

            private static HttpResponseMessage Redirect(string target)
            {
                var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                response.Headers.Location = new Uri(target);
                return response;
            }
        }
    }
}
