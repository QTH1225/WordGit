using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WordGit
{
    internal sealed class AiPreset
    {
        internal readonly string Name;
        internal readonly string BaseUrl;
        internal readonly string Model;
        internal readonly bool RequiresApiKey;

        internal AiPreset(string name, string baseUrl, string model, bool requiresApiKey)
        {
            Name = name;
            BaseUrl = baseUrl;
            Model = model;
            RequiresApiKey = requiresApiKey;
        }

        public override string ToString() { return Name; }
    }

    internal sealed class AiCommitSettings
    {
        private const string RegistryPath = @"Software\WordGit\AI";
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("WordGit.AI.Settings.v1");

        internal static readonly AiPreset[] Presets = new[]
        {
            new AiPreset("DeepSeek", "https://api.deepseek.com/v1", "deepseek-chat", true),
            new AiPreset(UiText.AiPresetQwen, "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus", true),
            new AiPreset(UiText.AiPresetGlm, "https://open.bigmodel.cn/api/paas/v4", "glm-4-flash", true),
            new AiPreset("OpenAI", "https://api.openai.com/v1", "gpt-4o-mini", true),
            new AiPreset(UiText.AiPresetOllama, "http://localhost:11434/v1", "qwen2.5:7b", false),
            new AiPreset(UiText.AiPresetCustom, "", "", true),
        };

        internal string BaseUrl { get; set; }
        internal string Model { get; set; }
        // Only filled right before an AI request (ServiceClient.ApiKey); settings read for display
        // carry HasStoredKey instead, so the key never lingers in the add-in.
        internal string ApiKey { get; set; }
        internal bool HasStoredKey { get; set; }
        internal string Style { get; set; } // "detailed" or "concise"
        internal string Language { get; set; } // "auto", "zh-CN", or "en"
        internal string ExtraPrompt { get; set; }

        internal bool IsLocalEndpoint
        {
            get { return CheckLocalEndpoint(BaseUrl); }
        }

        internal bool IsConfigured
        {
            get
            {
                if (String.IsNullOrWhiteSpace(BaseUrl) || String.IsNullOrWhiteSpace(Model)) return false;
                return IsLocalEndpoint || HasStoredKey || !String.IsNullOrWhiteSpace(ApiKey);
            }
        }

        internal static bool CheckLocalEndpoint(string url)
        {
            if (String.IsNullOrWhiteSpace(url)) return false;
            Uri parsed;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out parsed)) return false;
            return parsed.IsLoopback ||
                String.Equals(parsed.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                parsed.Host == "127.0.0.1" || parsed.Host == "::1";
        }

        // The AI section of the settings shared with WPS (kept by the kernel, the key encrypted there).
        internal static AiCommitSettings Load()
        {
            return From(SharedSettings.Current);
        }

        internal static AiCommitSettings From(AppSettings settings)
        {
            if (settings == null) return new AiCommitSettings { BaseUrl = "", Model = "", ApiKey = "", Style = "detailed" };
            return new AiCommitSettings
            {
                BaseUrl = settings.AiBaseUrl ?? "",
                Model = settings.AiModel ?? "",
                ApiKey = "",
                HasStoredKey = settings.HasApiKey,
                Style = settings.AiStyle == "concise" ? "concise" : "detailed",
                Language = String.IsNullOrEmpty(settings.AiLanguage) ? "auto" : settings.AiLanguage,
                ExtraPrompt = settings.AiExtraPrompt ?? "",
            };
        }

        // ---- settings of add-in versions before the shared kernel settings (migrated once) ----

        // The AI settings older versions kept in HKCU\Software\WordGit\AI (key DPAPI-protected), or null.
        internal static AiCommitSettings LoadLegacy()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RegistryPath, false))
                {
                    if (key == null) return null;
                    var style = (key.GetValue("Style") as string ?? "detailed").Trim();
                    var protectedKey = key.GetValue("ApiKeyProtected") as string;
                    return new AiCommitSettings
                    {
                        BaseUrl = (key.GetValue("BaseUrl") as string ?? "").Trim(),
                        Model = (key.GetValue("Model") as string ?? "").Trim(),
                        Style = style == "concise" ? "concise" : "detailed",
                        ApiKey = String.IsNullOrEmpty(protectedKey) ? "" : UnprotectSecret(protectedKey),
                    };
                }
            }
            catch (Exception error)
            {
                AppPaths.LogError("load legacy AI settings: " + error.Message);
                return null;
            }
        }

        internal static void DeleteLegacy()
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(RegistryPath, false); }
            catch (Exception) { }
        }

        // Encrypts the API key with Windows DPAPI (CurrentUser scope) via crypt32.dll so no extra
        // .NET assembly reference is required and the secret stays bound to the current Windows user.
        internal static string ProtectSecret(string plainText)
        {
            if (String.IsNullOrEmpty(plainText)) return "";
            var inputBytes = Encoding.UTF8.GetBytes(plainText);
            var inBlob = AllocBlob(inputBytes);
            var entropyBlob = AllocBlob(Entropy);
            var outBlob = new DataBlob();
            try
            {
                if (!CryptProtectData(ref inBlob, "WordGit AI API Key", ref entropyBlob, IntPtr.Zero, IntPtr.Zero, 0x1, out outBlob))
                    throw new InvalidOperationException(UiText.AiProtectFailed);
                var encrypted = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, encrypted, 0, outBlob.cbData);
                return Convert.ToBase64String(encrypted);
            }
            finally
            {
                FreeHGlobalBlob(inBlob);
                FreeHGlobalBlob(entropyBlob);
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }

        internal static string UnprotectSecret(string base64)
        {
            if (String.IsNullOrEmpty(base64)) return "";
            byte[] encrypted;
            try { encrypted = Convert.FromBase64String(base64); }
            catch (FormatException) { return ""; }
            var inBlob = AllocBlob(encrypted);
            var entropyBlob = AllocBlob(Entropy);
            var outBlob = new DataBlob();
            try
            {
                if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, 0x1, out outBlob))
                    return "";
                var plain = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, plain, 0, outBlob.cbData);
                return Encoding.UTF8.GetString(plain);
            }
            finally
            {
                FreeHGlobalBlob(inBlob);
                FreeHGlobalBlob(entropyBlob);
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            public int cbData;
            public IntPtr pbData;
        }

        private static DataBlob AllocBlob(byte[] bytes)
        {
            var ptr = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            return new DataBlob { cbData = bytes.Length, pbData = ptr };
        }

        private static void FreeHGlobalBlob(DataBlob blob)
        {
            if (blob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(blob.pbData);
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(ref DataBlob dataIn, string description, ref DataBlob optionalEntropy,
            IntPtr reserved, IntPtr promptStruct, int flags, out DataBlob dataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, ref DataBlob optionalEntropy,
            IntPtr reserved, IntPtr promptStruct, int flags, out DataBlob dataOut);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr hMem);
    }

    internal sealed class CommitSuggestion
    {
        internal string Subject { get; set; }
        internal string Body { get; set; }
        internal bool UsedAi { get; set; }
        internal string StatusNote { get; set; }
    }

    internal static class CommitAssistant
    {
        private static readonly HttpClient SharedHttp = CreateClient();
        private static readonly Regex ThinkBlockPattern = new Regex(@"<think>[\s\S]*?</think>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex FenceLinePattern = new Regex(@"^\s*```[A-Za-z0-9_-]*\s*$", RegexOptions.Compiled);
        private static readonly Regex TitlePrefixPattern = new Regex(@"^(?:提交标题|标题|Subject|Commit\s*Message)\s*[:：]\s*", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static HttpClient CreateClient()
        {
            EnsureTls12();
            return new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        }

        private static void EnsureTls12()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; }
            catch (NotSupportedException) { }
        }

        internal static Task<string> TestConnectionAsync(AiCommitSettings settings, CancellationToken cancellation)
        {
            return TestConnectionAsync(settings, SharedHttp, cancellation);
        }

        // A tiny chat request ("Reply OK") that checks the base URL, model and key; returns the
        // success line or throws with an actionable message.
        internal static async Task<string> TestConnectionAsync(AiCommitSettings settings, HttpClient client, CancellationToken cancellation)
        {
            if (settings == null || String.IsNullOrWhiteSpace(settings.BaseUrl))
                throw new InvalidOperationException(UiText.AiTestNeedBaseUrl);
            var endpoint = ResolveChatEndpoint(settings.BaseUrl);
            var model = (settings.Model ?? "").Trim();
            if (String.IsNullOrEmpty(model))
                throw new InvalidOperationException(UiText.AiNeedModel);
            var isLocal = AiCommitSettings.CheckLocalEndpoint(settings.BaseUrl);
            if (!isLocal && String.IsNullOrWhiteSpace(settings.ApiKey))
                throw new InvalidOperationException(UiText.AiNeedKey);

            var payload = new Dictionary<string, object>
            {
                { "model", model },
                { "temperature", 0.0 },
                { "max_tokens", 8 },
                {
                    "messages", new object[]
                    {
                        new Dictionary<string, object> { { "role", "user" }, { "content", "Reply OK" } }
                    }
                }
            };

            EnsureTls12();
            var watch = Stopwatch.StartNew();
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Post, endpoint))
                {
                    request.Content = new StringContent(Json.Send(payload), Encoding.UTF8, "application/json");
                    if (!String.IsNullOrWhiteSpace(settings.ApiKey))
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey.Trim());
                    using (var response = await client.SendAsync(request, cancellation))
                    {
                        watch.Stop();
                        var raw = await response.Content.ReadAsStringAsync();
                        if (!response.IsSuccessStatusCode)
                        {
                            var code = (int)response.StatusCode;
                            if (code == 401 || code == 403)
                                throw new InvalidOperationException(UiText.Format(UiText.AiTestUnauthorized, code));
                            if (code == 404)
                                throw new InvalidOperationException(UiText.AiTestNotFound);
                            if (code == 429)
                                throw new InvalidOperationException(UiText.AiTestRateLimited);
                            Dictionary<string, object> parsed = null;
                            try { parsed = Json.Parse(raw); }
                            catch (InvalidOperationException) { parsed = null; }
                            var apiError = ExtractApiError(parsed);
                            throw new InvalidOperationException(String.IsNullOrEmpty(apiError)
                                ? UiText.Format(UiText.AiHttpError, code)
                                : UiText.Format(UiText.AiApiError, apiError));
                        }
                        return UiText.Format(UiText.AiTestOk, watch.ElapsedMilliseconds, model);
                    }
                }
            }
            catch (HttpRequestException)
            {
                throw new InvalidOperationException(isLocal ? UiText.AiTestLocalUnreachable : UiText.AiTestUnreachable);
            }
            catch (TaskCanceledException)
            {
                if (cancellation.IsCancellationRequested) throw;
                throw new InvalidOperationException(UiText.AiTestTimeout);
            }
        }

        internal static async Task<CommitSuggestion> GenerateAsync(DiffSummary diff, string documentName, CancellationToken cancellation)
        {
            var settings = await Task.Run(() => AiCommitSettings.From(SharedSettings.Reload())).ConfigureAwait(true);
            if (settings.IsConfigured && settings.HasStoredKey)
                settings.ApiKey = await Task.Run(() => ServiceClient.Connect().ApiKey()).ConfigureAwait(true);
            return await GenerateAsync(diff, documentName, settings, SharedHttp, cancellation).ConfigureAwait(true);
        }

        internal static async Task<CommitSuggestion> GenerateAsync(DiffSummary diff, string documentName,
            AiCommitSettings settings, HttpClient client, CancellationToken cancellation)
        {
            if (diff == null) throw new InvalidOperationException(UiText.AiNoDiff);
            if (diff.Unchanged)
            {
                return new CommitSuggestion
                {
                    Subject = "",
                    Body = "",
                    UsedAi = false,
                    StatusNote = UiText.AiUnchanged
                };
            }

            if (settings == null || !settings.IsConfigured)
            {
                return new CommitSuggestion
                {
                    Subject = !diff.HasHead ? UiText.AiInitialSubject : (diff.SuggestedSubject ?? ""),
                    Body = diff.SuggestedBody ?? "",
                    UsedAi = false,
                    StatusNote = UiText.AiLocalNote
                };
            }

            var endpoint = ResolveChatEndpoint(settings.BaseUrl);
            var initialCommit = !diff.HasHead;
            var concise = !initialCommit && settings.Style == "concise";
            var systemPrompt = initialCommit ? UiText.AiPromptInitial : (concise ? UiText.AiPromptConcise : UiText.AiPromptDetailed);
            if (String.Equals(settings.Language, "zh-CN", StringComparison.OrdinalIgnoreCase))
                systemPrompt = systemPrompt + "\n" + UiText.AiPromptLangZh;
            else if (String.Equals(settings.Language, "en", StringComparison.OrdinalIgnoreCase))
                systemPrompt = systemPrompt + "\n" + UiText.AiPromptLangEn;
            if (!String.IsNullOrWhiteSpace(settings.ExtraPrompt))
                systemPrompt = systemPrompt + "\n" + settings.ExtraPrompt.Trim();

            var userPrompt = new StringBuilder();
            if (!String.IsNullOrWhiteSpace(documentName))
                userPrompt.AppendLine(UiText.Format(UiText.AiDocumentLine, documentName));
            userPrompt.AppendLine(diff.DiffText ?? "");

            var payload = new Dictionary<string, object>
            {
                { "model", settings.Model.Trim() },
                { "temperature", 0.2 },
                { "max_tokens", concise ? 80 : 320 },
                {
                    "messages", new object[]
                    {
                        new Dictionary<string, object> { { "role", "system" }, { "content", systemPrompt } },
                        new Dictionary<string, object> { { "role", "user" }, { "content", userPrompt.ToString().Trim() } }
                    }
                }
            };

            EnsureTls12();
            using (var request = new HttpRequestMessage(HttpMethod.Post, endpoint))
            {
                request.Content = new StringContent(Json.Send(payload), Encoding.UTF8, "application/json");
                if (!String.IsNullOrWhiteSpace(settings.ApiKey))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey.Trim());

                using (var response = await client.SendAsync(request, cancellation))
                {
                    var text = await response.Content.ReadAsStringAsync();
                    Dictionary<string, object> parsed = null;
                    try { parsed = Json.Parse(text); }
                    catch (InvalidOperationException) { parsed = null; }

                    if (!response.IsSuccessStatusCode)
                    {
                        var apiError = ExtractApiError(parsed);
                        throw new InvalidOperationException(String.IsNullOrEmpty(apiError)
                            ? UiText.Format(UiText.AiHttpError, (int)response.StatusCode)
                            : UiText.Format(UiText.AiApiError, apiError));
                    }

                    var rawContent = ExtractChoiceContent(parsed);
                    if (String.IsNullOrWhiteSpace(rawContent))
                        throw new InvalidOperationException(UiText.AiNoText);

                    var suggestion = ParseSuggestion(rawContent, concise);
                    if (initialCommit)
                    {
                        if (String.IsNullOrWhiteSpace(suggestion.Body) &&
                            !String.IsNullOrWhiteSpace(suggestion.Subject) &&
                            suggestion.Subject != UiText.AiInitialSubject)
                            suggestion.Body = "- " + suggestion.Subject;
                        suggestion.Subject = UiText.AiInitialSubject;
                        if (String.IsNullOrWhiteSpace(suggestion.Body))
                            suggestion.Body = diff.SuggestedBody ?? "";
                    }
                    suggestion.UsedAi = true;
                    suggestion.StatusNote = UiText.Format(UiText.AiGeneratedBy, settings.Model.Trim());
                    return suggestion;
                }
            }
        }

        internal static string ResolveChatEndpoint(string baseUrl)
        {
            var trimmed = (baseUrl ?? "").Trim().TrimEnd('/');
            Uri uri;
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new InvalidOperationException(UiText.AiInvalidEndpoint);
            if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
                return trimmed;
            return trimmed + "/chat/completions";
        }

        internal static CommitSuggestion ParseSuggestion(string rawContent, bool concise)
        {
            var cleaned = ThinkBlockPattern.Replace(rawContent ?? "", "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            var rawLines = cleaned.Split('\n');
            var lines = new List<string>();
            foreach (var raw in rawLines)
            {
                if (FenceLinePattern.IsMatch(raw)) continue;
                lines.Add(raw.TrimEnd());
            }

            var firstIndex = -1;
            for (var i = 0; i < lines.Count; i++)
            {
                if (!String.IsNullOrWhiteSpace(lines[i])) { firstIndex = i; break; }
            }
            if (firstIndex < 0)
                throw new InvalidOperationException(UiText.AiEmptyResult);

            var subject = lines[firstIndex].Trim();
            subject = TitlePrefixPattern.Replace(subject, "").Trim();
            if (subject.StartsWith("#", StringComparison.Ordinal))
                subject = subject.TrimStart('#').Trim();
            if (subject.Length >= 2 &&
                ((subject[0] == '"' && subject[subject.Length - 1] == '"') ||
                 (subject[0] == '“' && subject[subject.Length - 1] == '”')))
                subject = subject.Substring(1, subject.Length - 2).Trim();
            if (subject.Length > 120) subject = subject.Substring(0, 120).TrimEnd();

            var body = "";
            if (!concise && firstIndex + 1 < lines.Count)
            {
                var rest = new List<string>();
                for (var i = firstIndex + 1; i < lines.Count; i++) rest.Add(lines[i]);
                body = String.Join("\n", rest.ToArray()).Trim();
            }
            return new CommitSuggestion { Subject = subject, Body = body };
        }

        private static string ExtractChoiceContent(Dictionary<string, object> parsed)
        {
            var choices = Json.Array(parsed, "choices");
            if (choices.Length == 0) return null;
            var first = choices[0] as Dictionary<string, object>;
            var message = Json.Object(first, "message");
            return Json.String(message, "content") ?? Json.String(first, "text");
        }

        private static string ExtractApiError(Dictionary<string, object> parsed)
        {
            if (parsed == null) return null;
            var errorObj = Json.Object(parsed, "error");
            if (errorObj != null) return Json.String(errorObj, "message") ?? Json.String(errorObj, "code");
            return Json.String(parsed, "error") ?? Json.String(parsed, "message");
        }
    }

    internal sealed class DiffSummaryDialog : Form
    {
        private const int EmSetCueBanner = 0x1501;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        private readonly DiffBlocksView blocksView;
        private readonly TextBox searchBox;
        private readonly Label clearSearch;
        private readonly ThemedComboBox kindFilter;
        private readonly Label matchCountLabel;
        private readonly DiffSummary summaryData;
        private readonly Func<DiffBlock, int, DiffJumpResult> jumpHandler;
        private string jumpFeedback;
        private bool jumpFeedbackIsError;

        internal int VisibleBlockCount { get { return blocksView.VisibleBlockCount; } }
        internal int TotalBlockCount { get { return blocksView.TotalBlockCount; } }
        internal DiffBlock[] VisibleBlocks { get { return blocksView.CurrentVisibleBlocks; } }

        // Renders the kernel's rich inline-colored diff blocks with live keyword search, kind filtering,
        // and optional click-to-jump navigation into the open document.
        internal DiffSummaryDialog(DiffSummary summary, Func<DiffBlock, int, DiffJumpResult> onJump = null)
        {
            summaryData = summary ?? new DiffSummary();
            jumpHandler = onJump;
            Text = String.IsNullOrEmpty(summaryData.Title) ? "WordGit" : summaryData.Title;
            Font = DialogLayout.UiFont;
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            KeyPreview = true;

            var width = DialogLayout.ScaleWidth(690, Font);
            ClientSize = new Size(width, DialogLayout.ScaleWidth(510, Font));
            MinimumSize = new Size(Math.Min(width, DialogLayout.ScaleWidth(510, Font)), DialogLayout.ScaleWidth(360, Font));

            var layout = DialogLayout.Stack(5);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            var heading = DialogLayout.Label(summaryData.Heading ?? "");
            heading.Name = "summaryHeading";
            heading.Font = new Font(Font, FontStyle.Bold);
            heading.AutoEllipsis = true;
            heading.AutoSize = false;
            heading.Dock = DockStyle.Fill;
            heading.Height = Font.Height + 8;
            layout.Controls.Add(heading, 0, 0);

            var subRow = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 6)
            };
            subRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            subRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var subText = !String.IsNullOrWhiteSpace(summaryData.Glance) && !String.IsNullOrWhiteSpace(summaryData.Subtitle)
                ? summaryData.Glance + "  ·  " + summaryData.Subtitle
                : (!String.IsNullOrWhiteSpace(summaryData.Subtitle) ? summaryData.Subtitle : (summaryData.Glance ?? ""));
            var subtitle = new Label
            {
                Name = "summarySubtitle",
                Text = subText,
                AutoSize = false,
                AutoEllipsis = true,
                Dock = DockStyle.Fill,
                Height = Font.Height + 6,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0, 0, 8, 0),
                UseCompatibleTextRendering = false
            };
            DialogTheme.MarkMuted(subtitle);
            var legend = new DiffLegendControl { Name = "summaryLegend", Margin = new Padding(0) };
            subRow.Controls.Add(subtitle, 0, 0);
            subRow.Controls.Add(legend, 1, 0);
            layout.Controls.Add(subRow, 0, 1);

            // Search and kind-filter toolbar
            var filterRow = new TableLayoutPanel
            {
                Name = "summarySearchBar",
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 8)
            };
            filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            searchBox = new TextBox
            {
                Name = "summarySearch",
                BorderStyle = BorderStyle.None,
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                AccessibleName = UiText.SummarySearchName
            };
            DialogTheme.MarkFramedInput(searchBox);
            searchBox.HandleCreated += (sender, args) =>
            {
                try { SendMessage(searchBox.Handle, EmSetCueBanner, (IntPtr)1, UiText.SummarySearchPlaceholder); }
                catch { }
            };

            clearSearch = new Label
            {
                Name = "clearSummarySearch",
                Text = "×",
                AutoSize = false,
                Width = 20,
                Height = Font.Height + 4,
                TextAlign = ContentAlignment.MiddleCenter,
                Cursor = Cursors.Hand,
                Visible = false,
                Margin = new Padding(2, 0, 0, 0),
                UseCompatibleTextRendering = false,
                AccessibleName = UiText.PaneClearSearch
            };
            DialogTheme.MarkMuted(clearSearch);

            var searchInner = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0)
            };
            searchInner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            searchInner.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            searchInner.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            searchInner.Controls.Add(searchBox, 0, 0);
            searchInner.Controls.Add(clearSearch, 1, 0);

            var searchFrame = new Panel
            {
                Name = "summarySearchFrame",
                Dock = DockStyle.Fill,
                Height = Math.Max(28, Font.Height + 12),
                Padding = new Padding(7, 4, 4, 4),
                Margin = new Padding(0, 0, 8, 0)
            };
            DialogTheme.MarkInputFrame(searchFrame);
            searchFrame.Paint += (sender, args) =>
            {
                var theme = PaneTheme.Current();
                var border = searchBox.Focused ? theme.Accent : theme.Border;
                using (var pen = new Pen(border))
                    args.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, searchFrame.Width - 1), Math.Max(0, searchFrame.Height - 1));
            };
            searchBox.GotFocus += (sender, args) => searchFrame.Invalidate();
            searchBox.LostFocus += (sender, args) => searchFrame.Invalidate();
            searchFrame.MouseDown += (sender, args) => { if (!searchBox.Focused) searchBox.Focus(); };
            searchFrame.Controls.Add(searchInner);

            kindFilter = new ThemedComboBox
            {
                Name = "summaryKindFilter",
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = DialogLayout.ScaleWidth(106, Font),
                Margin = new Padding(0),
                AccessibleName = UiText.SummaryFilterName
            };
            kindFilter.Items.AddRange(new object[]
            {
                UiText.SummaryFilterAll,
                UiText.SummaryFilterModified,
                UiText.SummaryFilterAdded,
                UiText.SummaryFilterRemoved,
                UiText.SummaryFilterComment,
                UiText.SummaryFilterFormatted
            });
            kindFilter.SelectedIndex = 0;

            filterRow.Controls.Add(searchFrame, 0, 0);
            filterRow.Controls.Add(kindFilter, 1, 0);
            layout.Controls.Add(filterRow, 0, 2);

            // Scrollable inline-colored diff blocks canvas inside a 1px themed frame
            blocksView = new DiffBlocksView(EffectiveBlocks(summaryData), summaryData.OmittedBlocks, jumpHandler != null)
            {
                Name = "summaryBlocks",
                Dock = DockStyle.Fill,
                AccessibleName = UiText.SummaryContentName
            };
            if (jumpHandler != null)
            {
                blocksView.BlockActivated += (block, displayIndex) =>
                {
                    var result = jumpHandler(block, displayIndex);
                    if (result != null)
                    {
                        jumpFeedback = result.Message;
                        jumpFeedbackIsError = !result.Ok || result.IsWarning;
                        UpdateMatchCountLabel();
                    }
                };
            }
            var blocksFrame = new Panel
            {
                Name = "summaryBlocksFrame",
                Dock = DockStyle.Fill,
                Padding = new Padding(1),
                Margin = new Padding(0)
            };
            DialogTheme.MarkInputFrame(blocksFrame);
            blocksFrame.Paint += (sender, args) =>
            {
                using (var pen = new Pen(PaneTheme.Current().Border))
                    args.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, blocksFrame.Width - 1), Math.Max(0, blocksFrame.Height - 1));
            };
            blocksFrame.Controls.Add(blocksView);
            layout.Controls.Add(blocksFrame, 0, 3);

            // Footer: match count on the left, Copy & Close buttons on the right
            var footerRow = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0, 10, 0, 0)
            };
            footerRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footerRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            matchCountLabel = new Label
            {
                Name = "summaryMatchCount",
                AutoSize = false,
                AutoEllipsis = true,
                Dock = DockStyle.Fill,
                Height = Font.Height + 8,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0, 2, 8, 2),
                UseCompatibleTextRendering = false
            };
            DialogTheme.MarkMuted(matchCountLabel);

            var actions = DialogLayout.Buttons(true);
            actions.Margin = new Padding(0);
            var close = DialogLayout.Button(UiText.CommonClose);
            close.DialogResult = DialogResult.Cancel;
            // Modeless forms do not close automatically on DialogResult alone.
            close.Click += (sender, args) => Close();
            var copy = DialogLayout.Button(UiText.SummaryCopy);
            copy.Name = "summaryCopy";
            copy.Click += (sender, args) =>
            {
                try
                {
                    var textToCopy = IsFiltered()
                        ? blocksView.BuildFilteredPlainText(summaryData.Heading)
                        : (summaryData.Text ?? "").Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
                    if (!String.IsNullOrEmpty(textToCopy))
                    {
                        Clipboard.SetText(textToCopy);
                        copy.Text = UiText.SummaryCopied;
                    }
                }
                catch (ExternalException) { }
            };
            actions.Controls.Add(close);
            actions.Controls.Add(copy);
            footerRow.Controls.Add(matchCountLabel, 0, 0);
            footerRow.Controls.Add(actions, 1, 0);
            layout.Controls.Add(footerRow, 0, 4);

            Action applyFilter = () =>
            {
                jumpFeedback = null;
                jumpFeedbackIsError = false;
                clearSearch.Visible = !String.IsNullOrEmpty(searchBox.Text);
                blocksView.ApplyFilter(searchBox.Text, SelectedKindCode());
                UpdateMatchCountLabel();
                if (copy.Text != UiText.SummaryCopy) copy.Text = UiText.SummaryCopy;
            };
            searchBox.TextChanged += (sender, args) => applyFilter();
            kindFilter.SelectedIndexChanged += (sender, args) => applyFilter();
            clearSearch.Click += (sender, args) =>
            {
                searchBox.Text = "";
                searchBox.Focus();
            };
            KeyDown += (sender, args) =>
            {
                if (args.Control && args.KeyCode == Keys.F)
                {
                    args.SuppressKeyPress = true;
                    searchBox.Focus();
                    searchBox.SelectAll();
                }
                else if (args.KeyCode == Keys.Escape && (!String.IsNullOrEmpty(searchBox.Text) || kindFilter.SelectedIndex != 0))
                {
                    args.SuppressKeyPress = true;
                    searchBox.Text = "";
                    kindFilter.SelectedIndex = 0;
                }
            };
            FontChanged += (sender, args) =>
            {
                var oldHeadingFont = heading.Font;
                heading.Font = new Font(Font, FontStyle.Bold);
                if (oldHeadingFont != null && !ReferenceEquals(oldHeadingFont, Font)) oldHeadingFont.Dispose();
                heading.Height = Font.Height + 8;
                subtitle.Height = Font.Height + 6;
                searchFrame.Height = Math.Max(28, Font.Height + 12);
                legend.RecalculateSize();
                blocksView.InvalidateLayout();
            };

            CancelButton = close;
            ActiveControl = searchBox;
            UpdateMatchCountLabel();
            DialogLayout.UseCrispText(this);
            PaneTheme.ConfigureScrollbars(blocksView, () => PaneTheme.Current());
        }

        private bool IsFiltered()
        {
            return !String.IsNullOrWhiteSpace(searchBox.Text) || kindFilter.SelectedIndex != 0;
        }

        private string SelectedKindCode()
        {
            switch (kindFilter.SelectedIndex)
            {
                case 1: return "modified";
                case 2: return "added";
                case 3: return "removed";
                case 4: return "comment";
                case 5: return "formatted";
                default: return "all";
            }
        }

        private void UpdateMatchCountLabel()
        {
            var theme = PaneTheme.Current();
            if (!String.IsNullOrEmpty(jumpFeedback))
            {
                matchCountLabel.Text = jumpFeedback;
                matchCountLabel.ForeColor = jumpFeedbackIsError ? theme.ErrorInk : theme.Accent;
                return;
            }
            matchCountLabel.ForeColor = theme.MutedInk;
            var total = blocksView.CountableBlockCount;
            if (total == 0)
            {
                matchCountLabel.Text = "";
                return;
            }
            var countText = IsFiltered()
                ? UiText.Format(UiText.SummaryMatchCount, blocksView.VisibleBlockCount, total)
                : UiText.Format(UiText.SummaryTotalCount, total);
            matchCountLabel.Text = jumpHandler != null ? countText + "  ·  " + UiText.SummaryJumpHint : countText;
        }

        internal static DiffBlock[] EffectiveBlocks(DiffSummary summary)
        {
            if (summary != null && summary.Blocks != null && summary.Blocks.Length > 0)
                return summary.Blocks;
            return ParseFallbackBlocks(summary == null ? "" : (summary.Text ?? summary.DiffText ?? ""));
        }

        // Fallback parser for plain-text summaries (e.g. unit-test mocks without kernel `blocks`).
        private static DiffBlock[] ParseFallbackBlocks(string rawText)
        {
            var normalized = (rawText ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            if (normalized.Length == 0)
                return new[] { new DiffBlock { Kind = "note", Spans = new[] { new DiffSpan { Op = "eq", Text = "" } } } };

            var lines = normalized.Split('\n');
            var result = new List<DiffBlock>();
            string currentSection = null;
            var pendingDels = new List<string>();
            var pendingIns = new List<string>();

            Action flushHunk = () =>
            {
                var paired = Math.Min(pendingDels.Count, pendingIns.Count);
                for (var k = 0; k < paired; k++)
                {
                    result.Add(new DiffBlock
                    {
                        Kind = "modified",
                        Section = currentSection,
                        Spans = SimpleInlineSpans(pendingDels[k], pendingIns[k])
                    });
                }
                for (var k = paired; k < pendingDels.Count; k++)
                {
                    result.Add(new DiffBlock
                    {
                        Kind = "removed",
                        Section = currentSection,
                        Spans = new[] { new DiffSpan { Op = "del", Text = pendingDels[k] } }
                    });
                }
                for (var k = paired; k < pendingIns.Count; k++)
                {
                    result.Add(new DiffBlock
                    {
                        Kind = "added",
                        Section = currentSection,
                        Spans = new[] { new DiffSpan { Op = "ins", Text = pendingIns[k] } }
                    });
                }
                pendingDels.Clear();
                pendingIns.Clear();
            };

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimEnd();
                if (line.Length == 0)
                {
                    flushHunk();
                    continue;
                }
                if (line.StartsWith("## ", StringComparison.Ordinal))
                {
                    flushHunk();
                    currentSection = line.Substring(3).Trim();
                    continue;
                }
                if (line.StartsWith("- ", StringComparison.Ordinal))
                {
                    if (pendingIns.Count > 0) flushHunk();
                    pendingDels.Add(line.Substring(2));
                    continue;
                }
                if (line.StartsWith("+ ", StringComparison.Ordinal))
                {
                    pendingIns.Add(line.Substring(2));
                    continue;
                }
                if (line.StartsWith("✓ ", StringComparison.Ordinal))
                {
                    flushHunk();
                    result.Add(new DiffBlock
                    {
                        Kind = "commentResolved",
                        Section = currentSection,
                        Spans = new[] { new DiffSpan { Op = "eq", Text = line.Substring(2) } }
                    });
                    continue;
                }
                // Skip header stats lines if real hunks follow; keep if it's the only note.
                flushHunk();
                if (!line.StartsWith("改动统计：", StringComparison.Ordinal) &&
                    !line.StartsWith("涉及章节：", StringComparison.Ordinal) &&
                    !line.StartsWith("Changes:", StringComparison.Ordinal) &&
                    !line.StartsWith("Sections:", StringComparison.Ordinal))
                {
                    result.Add(new DiffBlock
                    {
                        Kind = "note",
                        Section = currentSection,
                        Spans = new[] { new DiffSpan { Op = "eq", Text = line } }
                    });
                }
            }
            flushHunk();
            if (result.Count == 0)
            {
                result.Add(new DiffBlock
                {
                    Kind = "note",
                    Spans = new[] { new DiffSpan { Op = "eq", Text = normalized } }
                });
            }
            return result.ToArray();
        }

        internal static DiffSpan[] SimpleInlineSpans(string oldText, string newText)
        {
            oldText = oldText ?? "";
            newText = newText ?? "";
            if (oldText == newText) return new[] { new DiffSpan { Op = "eq", Text = newText } };
            var prefix = 0;
            var minLen = Math.Min(oldText.Length, newText.Length);
            while (prefix < minLen && oldText[prefix] == newText[prefix]) prefix++;
            var suffix = 0;
            while (suffix < minLen - prefix &&
                oldText[oldText.Length - 1 - suffix] == newText[newText.Length - 1 - suffix])
            {
                suffix++;
            }
            var shared = prefix + suffix;
            var total = oldText.Length + newText.Length;
            if (total > 0 && (shared * 2.0 / total) < 0.30 && !(shared >= 2 && total <= 14))
            {
                return new[]
                {
                    new DiffSpan { Op = "del", Text = oldText },
                    new DiffSpan { Op = "ins", Text = newText }
                };
            }
            var spans = new List<DiffSpan>();
            if (prefix > 0) spans.Add(new DiffSpan { Op = "eq", Text = oldText.Substring(0, prefix) });
            var delLen = oldText.Length - prefix - suffix;
            if (delLen > 0) spans.Add(new DiffSpan { Op = "del", Text = oldText.Substring(prefix, delLen) });
            var insLen = newText.Length - prefix - suffix;
            if (insLen > 0) spans.Add(new DiffSpan { Op = "ins", Text = newText.Substring(prefix, insLen) });
            if (suffix > 0) spans.Add(new DiffSpan { Op = "eq", Text = oldText.Substring(oldText.Length - suffix) });
            return spans.ToArray();
        }
    }

    internal sealed class DiffLegendControl : Control
    {
        internal DiffLegendControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            TabStop = false;
            RecalculateSize();
        }

        internal void RecalculateSize()
        {
            var f = Font ?? DialogLayout.UiFont;
            var w1 = TextRenderer.MeasureText(UiText.SummaryLegendDelete, f, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width + 12;
            var w2 = TextRenderer.MeasureText(UiText.SummaryLegendInsert, f, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width + 12;
            Size = new Size(w1 + w2 + 8, f.Height + 6);
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            RecalculateSize();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var theme = PaneTheme.Current();
            var f = Font ?? DialogLayout.UiFont;
            var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter;
            var highContrast = SystemInformation.HighContrast;
            var delBg = highContrast ? SystemColors.Window : (theme.IsDark ? Color.FromArgb(92, 38, 40) : Color.FromArgb(255, 226, 224));
            var delFg = highContrast ? SystemColors.WindowText : (theme.IsDark ? Color.FromArgb(255, 154, 150) : Color.FromArgb(180, 35, 28));
            var insBg = highContrast ? SystemColors.Highlight : (theme.IsDark ? Color.FromArgb(32, 82, 50) : Color.FromArgb(214, 245, 225));
            var insFg = highContrast ? SystemColors.HighlightText : (theme.IsDark ? Color.FromArgb(126, 231, 162) : Color.FromArgb(20, 118, 56));

            var w1 = TextRenderer.MeasureText(e.Graphics, UiText.SummaryLegendDelete, f, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width + 10;
            var w2 = TextRenderer.MeasureText(e.Graphics, UiText.SummaryLegendInsert, f, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width + 10;
            var pillH = f.Height + 4;
            var y = Math.Max(0, (Height - pillH) / 2);

            var r1 = new Rectangle(0, y, w1, pillH);
            using (var b1 = new SolidBrush(delBg)) e.Graphics.FillRectangle(b1, r1);
            TextRenderer.DrawText(e.Graphics, UiText.SummaryLegendDelete, f, r1, delFg, flags);
            var strikeY = r1.Top + r1.Height / 2;
            using (var pen = new Pen(delFg, 1f))
                e.Graphics.DrawLine(pen, r1.Left + 4, strikeY, r1.Right - 5, strikeY);

            var r2 = new Rectangle(w1 + 6, y, w2, pillH);
            using (var b2 = new SolidBrush(insBg)) e.Graphics.FillRectangle(b2, r2);
            TextRenderer.DrawText(e.Graphics, UiText.SummaryLegendInsert, f, r2, insFg, flags);
        }
    }

    internal sealed class DiffBlocksView : Panel
    {
        private const TextFormatFlags MeasureFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

        private sealed class StyledRun
        {
            internal string Op;
            internal string Text;
            internal bool SearchHit;
            internal int X;
            internal int Width;
        }

        private sealed class LayoutLine
        {
            internal int Y;
            internal readonly List<StyledRun> Runs = new List<StyledRun>();
        }

        private sealed class LayoutCard
        {
            internal DiffBlock Block;
            internal int DisplayIndex;
            internal string SectionHeader;
            internal bool SectionSearchHit;
            internal int SectionY;
            internal int SectionHeight;
            internal Rectangle CardBounds;
            internal string BadgeText;
            internal Rectangle BadgeBounds;
            internal string PageText;
            internal bool PageSearchHit;
            internal Rectangle PageBounds;
            internal readonly List<LayoutLine> Lines = new List<LayoutLine>();
        }

        private DiffBlock[] allBlocks;
        private int omittedBlocks;
        private readonly bool jumpEnabled;
        private readonly bool compactSidebar;
        private const int CompactMaxLines = 4;
        private DiffBlock[] filteredBlocks;
        private readonly List<LayoutCard> cards = new List<LayoutCard>();
        private string searchQuery = "";
        private string kindFilter = "all";
        private int lastLayoutWidth = -1;
        private bool layoutDirty = true;
        private int hoveredCardIndex = -1;
        private int activeCardIndex = -1;
        private Font badgeFont;
        private Font sectionFont;

        internal event Action<DiffBlock, int> BlockActivated;

        internal int VisibleBlockCount { get { return filteredBlocks == null ? 0 : CountChangeBlocks(filteredBlocks); } }
        internal int CountableBlockCount { get { return CountChangeBlocks(allBlocks); } }
        internal int TotalBlockCount { get { return allBlocks.Length; } }
        internal DiffBlock[] CurrentVisibleBlocks { get { return filteredBlocks ?? new DiffBlock[0]; } }

        internal DiffBlocksView(DiffBlock[] blocks, int omitted, bool canJump = false, bool compact = false)
        {
            allBlocks = blocks ?? new DiffBlock[0];
            omittedBlocks = Math.Max(0, omitted);
            jumpEnabled = canJump;
            compactSidebar = compact;
            filteredBlocks = allBlocks;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AutoScroll = true;
            TabStop = true;
            RebuildDerivedFonts();
        }

        internal void UpdateBlocks(DiffBlock[] blocks, int omitted, bool preserveScroll = true)
        {
            var prevScrollY = preserveScroll ? -AutoScrollPosition.Y : 0;
            allBlocks = blocks ?? new DiffBlock[0];
            omittedBlocks = Math.Max(0, omitted);
            var list = new List<DiffBlock>(allBlocks.Length);
            for (var i = 0; i < allBlocks.Length; i++)
            {
                var block = allBlocks[i];
                if (block != null && MatchesFilter(block, searchQuery, kindFilter))
                    list.Add(block);
            }
            filteredBlocks = list.ToArray();
            hoveredCardIndex = -1;
            activeCardIndex = -1;
            Cursor = Cursors.Default;
            layoutDirty = true;
            EnsureLayout();
            if (preserveScroll && prevScrollY > 0)
            {
                var maxScroll = Math.Max(0, AutoScrollMinSize.Height - ClientSize.Height);
                AutoScrollPosition = new Point(0, Math.Min(prevScrollY, maxScroll));
            }
            else
            {
                AutoScrollPosition = new Point(0, 0);
            }
            Invalidate();
        }

        internal bool ActivateBlockAtIndex(int visibleIndex)
        {
            EnsureLayout();
            if (!jumpEnabled || visibleIndex < 0 || visibleIndex >= cards.Count) return false;
            var card = cards[visibleIndex];
            if (!DiffNavigation.CanJump(card.Block)) return false;
            activeCardIndex = visibleIndex;
            Invalidate();
            if (BlockActivated != null) BlockActivated(card.Block, card.DisplayIndex);
            return true;
        }

        private int HitTestCard(Point clientPoint)
        {
            EnsureLayout();
            var scrollY = AutoScrollPosition.Y;
            for (var i = 0; i < cards.Count; i++)
            {
                var card = cards[i];
                if (!DiffNavigation.CanJump(card.Block)) continue;
                var rect = new Rectangle(card.CardBounds.X, card.CardBounds.Y + scrollY, card.CardBounds.Width, card.CardBounds.Height);
                if (rect.Contains(clientPoint)) return i;
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!jumpEnabled) return;
            var hit = HitTestCard(e.Location);
            if (hit != hoveredCardIndex)
            {
                hoveredCardIndex = hit;
                Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoveredCardIndex >= 0)
            {
                hoveredCardIndex = -1;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (!jumpEnabled || e.Button != MouseButtons.Left) return;
            var hit = HitTestCard(e.Location);
            if (hit >= 0) ActivateBlockAtIndex(hit);
        }

        private static int CountChangeBlocks(DiffBlock[] list)
        {
            if (list == null) return 0;
            var count = 0;
            for (var i = 0; i < list.Length; i++)
                if (DiffNavigation.CanJump(list[i])) count++;
            return count;
        }

        private static string PageLabelForBlock(DiffBlock block)
        {
            if (block == null || !block.Page.HasValue || block.Page.Value <= 0) return null;
            return UiText.Format(UiText.SummaryPageLabel, block.Page.Value);
        }

        internal void ApplyFilter(string query, string kind)
        {
            var nextQuery = (query ?? "").Trim();
            var nextKind = String.IsNullOrEmpty(kind) ? "all" : kind;
            if (String.Equals(searchQuery, nextQuery, StringComparison.Ordinal) &&
                String.Equals(kindFilter, nextKind, StringComparison.Ordinal))
                return;

            searchQuery = nextQuery;
            kindFilter = nextKind;
            var list = new List<DiffBlock>(allBlocks.Length);
            for (var i = 0; i < allBlocks.Length; i++)
            {
                var block = allBlocks[i];
                if (block != null && MatchesFilter(block, searchQuery, kindFilter))
                    list.Add(block);
            }
            filteredBlocks = list.ToArray();
            hoveredCardIndex = -1;
            activeCardIndex = -1;
            Cursor = Cursors.Default;
            layoutDirty = true;
            AutoScrollPosition = new Point(0, 0);
            EnsureLayout();
            Invalidate();
        }

        internal string BuildFilteredPlainText(string heading)
        {
            var sb = new StringBuilder();
            if (!String.IsNullOrEmpty(heading)) sb.AppendLine(heading);
            string lastSec = null;
            for (var i = 0; i < filteredBlocks.Length; i++)
            {
                var b = filteredBlocks[i];
                if (!String.IsNullOrEmpty(b.Section) && b.Section != lastSec)
                {
                    sb.AppendLine();
                    sb.Append("## ").AppendLine(b.Section);
                    lastSec = b.Section;
                }
                sb.AppendLine(ReadableBlockText(b));
            }
            return sb.ToString().Trim();
        }

        private static string ReadableBlockText(DiffBlock block)
        {
            if (block == null || block.Spans == null) return "";
            var sb = new StringBuilder();
            if (block.Kind == "formatted") sb.Append("[").Append(block.Detail).Append("] ");
            for (var i = 0; i < block.Spans.Length; i++)
            {
                var s = block.Spans[i];
                if (s == null || String.IsNullOrEmpty(s.Text)) continue;
                if (s.Op == "del" && block.Kind == "modified")
                    sb.Append("[-").Append(s.Text).Append("]");
                else if (s.Op == "ins" && block.Kind == "modified")
                    sb.Append("[+").Append(s.Text).Append("]");
                else
                    sb.Append(s.Text);
            }
            return sb.ToString();
        }

        private static bool MatchesFilter(DiffBlock block, string query, string kind)
        {
            if (kind != "all")
            {
                if (kind == "comment")
                {
                    if (block.Kind == null || !block.Kind.StartsWith("comment", StringComparison.Ordinal))
                        return false;
                }
                else if (!String.Equals(block.Kind, kind, StringComparison.Ordinal))
                {
                    return false;
                }
            }
            if (String.IsNullOrEmpty(query)) return true;
            if (!String.IsNullOrEmpty(block.Section) &&
                block.Section.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            var pageLabel = PageLabelForBlock(block);
            if (!String.IsNullOrEmpty(pageLabel) &&
                pageLabel.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (block.Spans == null || block.Spans.Length == 0) return false;

            var full = new StringBuilder();
            var oldOnly = new StringBuilder();
            var newOnly = new StringBuilder();
            for (var i = 0; i < block.Spans.Length; i++)
            {
                var span = block.Spans[i];
                if (span == null || String.IsNullOrEmpty(span.Text)) continue;
                full.Append(span.Text);
                if (span.Op != "ins") oldOnly.Append(span.Text);
                if (span.Op != "del") newOnly.Append(span.Text);
            }
            return full.ToString().IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                oldOnly.ToString().IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                newOnly.ToString().IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal void InvalidateLayout()
        {
            RebuildDerivedFonts();
            layoutDirty = true;
            EnsureLayout();
            Invalidate();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            RebuildDerivedFonts();
            layoutDirty = true;
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            var w = ClientSize.Width;
            if (w > 0 && w != lastLayoutWidth)
            {
                layoutDirty = true;
                EnsureLayout();
                Invalidate();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (badgeFont != null) { badgeFont.Dispose(); badgeFont = null; }
                if (sectionFont != null) { sectionFont.Dispose(); sectionFont = null; }
            }
            base.Dispose(disposing);
        }

        private void RebuildDerivedFonts()
        {
            var baseFont = Font ?? DialogLayout.UiFont;
            var oldBadge = badgeFont;
            var oldSection = sectionFont;
            badgeFont = new Font(baseFont.FontFamily, Math.Max(7.5f, baseFont.SizeInPoints - 1f), FontStyle.Regular);
            sectionFont = new Font(baseFont, FontStyle.Bold);
            if (oldBadge != null) oldBadge.Dispose();
            if (oldSection != null) oldSection.Dispose();
        }

        private void EnsureLayout()
        {
            var width = ClientSize.Width;
            if (width <= 20) return;
            if (!layoutDirty && width == lastLayoutWidth) return;

            using (var g = CreateGraphics())
            {
                BuildLayoutPass(g, width);
                // If vertical scrollbar visibility toggled ClientSize.Width, re-measure once at final width.
                if (ClientSize.Width > 20 && ClientSize.Width != width)
                    BuildLayoutPass(g, ClientSize.Width);
            }
        }

        private void BuildLayoutPass(Graphics g, int viewportWidth)
        {
            cards.Clear();
            lastLayoutWidth = viewportWidth;
            layoutDirty = false;

            var baseFont = Font ?? DialogLayout.UiFont;
            var lineHeight = baseFont.Height + (compactSidebar ? 6 : 8);
            var outerPadX = compactSidebar ? 4 : 10;
            var cardPadY = compactSidebar ? 12 : 16;
            var cardGapY = compactSidebar ? 6 : 8;
            var cardWidth = Math.Max(120, viewportWidth - outerPadX * 2);
            var y = compactSidebar ? 6 : 10;
            string lastSection = null;

            if (filteredBlocks.Length == 0)
            {
                AutoScrollMinSize = new Size(0, Math.Max(80, ClientSize.Height - 4));
                return;
            }

            var stableNumbers = new Dictionary<DiffBlock, int>(allBlocks.Length);
            var runningNumber = 0;
            for (var k = 0; k < allBlocks.Length; k++)
            {
                var item = allBlocks[k];
                if (DiffNavigation.CanJump(item) && !stableNumbers.ContainsKey(item))
                    stableNumbers[item] = ++runningNumber;
            }
            var jumpPillReserve = jumpEnabled
                ? TextRenderer.MeasureText(g, UiText.SummaryJumpAction, badgeFont, Size.Empty, MeasureFlags).Width + 20
                : 0;
            var displayIndex = 0;
            for (var bIdx = 0; bIdx < filteredBlocks.Length; bIdx++)
            {
                var block = filteredBlocks[bIdx];
                if (block == null) continue;
                var stableNumber = 0;
                if (DiffNavigation.CanJump(block))
                {
                    if (!stableNumbers.TryGetValue(block, out stableNumber))
                        stableNumber = ++displayIndex;
                }
                var card = new LayoutCard { Block = block, DisplayIndex = stableNumber };

                if (!String.IsNullOrEmpty(block.Section) && !String.Equals(block.Section, lastSection, StringComparison.Ordinal))
                {
                    lastSection = block.Section;
                    card.SectionHeader = block.Section;
                    card.SectionSearchHit = !String.IsNullOrEmpty(searchQuery) &&
                        block.Section.IndexOf(searchQuery, StringComparison.OrdinalIgnoreCase) >= 0;
                    card.SectionY = y;
                    card.SectionHeight = sectionFont.Height + 10;
                    y += card.SectionHeight + 2;
                }

                var cardTop = y;
                var textLeft = outerPadX + (compactSidebar ? 9 : 12);
                var textRight = outerPadX + cardWidth - (compactSidebar ? 7 : 10);
                var maxTextWidth = Math.Max(60, textRight - textLeft);
                var lineY = cardTop + (compactSidebar ? 6 : 8);
                var firstLineOffset = 0;

                card.BadgeText = block.Kind == "formatted"
                    ? UiText.Format(UiText.SummaryBadgeFormatted, block.Detail ?? "") : BadgeForKind(block.Kind);
                if (!String.IsNullOrEmpty(card.BadgeText))
                {
                    var bw = TextRenderer.MeasureText(g, card.BadgeText, badgeFont, Size.Empty, MeasureFlags).Width + 10;
                    var bh = badgeFont.Height + 4;
                    card.BadgeBounds = new Rectangle(textLeft, lineY + Math.Max(0, (baseFont.Height + 2 - bh) / 2), bw, bh);
                    firstLineOffset = bw + 6;
                }

                var rightInset = (jumpEnabled && DiffNavigation.CanJump(block) && maxTextWidth - jumpPillReserve >= 80) ? jumpPillReserve : 0;
                card.PageText = PageLabelForBlock(block);
                card.PageSearchHit = !String.IsNullOrEmpty(card.PageText) && !String.IsNullOrEmpty(searchQuery) &&
                    card.PageText.IndexOf(searchQuery, StringComparison.OrdinalIgnoreCase) >= 0;
                if (!String.IsNullOrEmpty(card.PageText))
                {
                    var pw = TextRenderer.MeasureText(g, card.PageText, badgeFont, Size.Empty, MeasureFlags).Width + 8;
                    var ph = badgeFont.Height + 4;
                    var px = textLeft + firstLineOffset;
                    var line1Limit = textRight - rightInset;
                    if (px + pw <= line1Limit)
                    {
                        card.PageBounds = new Rectangle(px, lineY + Math.Max(0, (baseFont.Height + 2 - ph) / 2), pw, ph);
                        firstLineOffset += pw + 6;
                    }
                    else
                    {
                        card.PageBounds = Rectangle.Empty;
                    }
                }

                var segments = SliceSearchHits(block.Spans, searchQuery);
                WrapSegmentsIntoLines(g, baseFont, segments, textLeft, firstLineOffset, maxTextWidth, lineY, lineHeight, card.Lines, rightInset);
                if (compactSidebar && String.IsNullOrEmpty(searchQuery) && card.Lines.Count > CompactMaxLines)
                {
                    card.Lines.RemoveRange(CompactMaxLines, card.Lines.Count - CompactMaxLines);
                    AppendCompactEllipsis(g, baseFont, card.Lines[CompactMaxLines - 1], textLeft, textRight);
                }
                var lineCount = Math.Max(1, card.Lines.Count);
                var cardHeight = cardPadY + lineCount * lineHeight - 4;
                card.CardBounds = new Rectangle(outerPadX, cardTop, cardWidth, cardHeight);
                cards.Add(card);
                y = cardTop + cardHeight + cardGapY;
            }

            if (omittedBlocks > 0 && String.IsNullOrEmpty(searchQuery) && kindFilter == "all")
            {
                var noteBlock = new DiffBlock
                {
                    Kind = "note",
                    Spans = new[] { new DiffSpan { Op = "eq", Text = UiText.Format(UiText.SummaryOmitted, omittedBlocks) } }
                };
                var noteCard = new LayoutCard { Block = noteBlock };
                var notePadX = compactSidebar ? 9 : 12;
                var notePadRight = compactSidebar ? 7 : 10;
                var noteTopPad = compactSidebar ? 6 : 8;
                var textLeft = outerPadX + notePadX;
                var maxTextWidth = Math.Max(60, cardWidth - notePadX - notePadRight);
                WrapSegmentsIntoLines(g, baseFont, SliceSearchHits(noteBlock.Spans, ""), textLeft, 0, maxTextWidth, y + noteTopPad, lineHeight, noteCard.Lines);
                var cardHeight = cardPadY + Math.Max(1, noteCard.Lines.Count) * lineHeight - 4;
                noteCard.CardBounds = new Rectangle(outerPadX, y, cardWidth, cardHeight);
                cards.Add(noteCard);
                y += cardHeight + cardGapY;
            }

            AutoScrollMinSize = new Size(0, y + 4);
        }

        private static int PreviousTextElementBoundary(string text, int length)
        {
            if (String.IsNullOrEmpty(text) || length <= 0) return 0;
            if (length >= 2 && Char.IsLowSurrogate(text[length - 1]) && Char.IsHighSurrogate(text[length - 2]))
                return length - 2;
            var starts = System.Globalization.StringInfo.ParseCombiningCharacters(text.Substring(0, length));
            if (starts.Length == 0) return 0;
            return starts[starts.Length - 1];
        }

        private static void AppendCompactEllipsis(Graphics g, Font baseFont, LayoutLine tailLine, int textLeft, int textRight)
        {
            if (tailLine == null) return;
            const string Ellipsis = "…";
            var ellipsisW = TextRenderer.MeasureText(g, Ellipsis, baseFont, Size.Empty, MeasureFlags).Width;
            var runs = tailLine.Runs;
            while (runs.Count > 0)
            {
                var tailRun = runs[runs.Count - 1];
                var isPill = tailRun.Op == "del" || tailRun.Op == "ins" || tailRun.SearchHit;
                var gap = isPill ? 1 : 0;
                if (tailRun.X + tailRun.Width + gap + ellipsisW <= textRight)
                {
                    runs.Add(new StyledRun { Op = "eq", Text = Ellipsis, X = tailRun.X + tailRun.Width + gap, Width = ellipsisW });
                    return;
                }
                var text = tailRun.Text ?? "";
                var len = text.Length;
                while (len > 0)
                {
                    len = PreviousTextElementBoundary(text, len);
                    if (len <= 0) break;
                    var trimmed = text.Substring(0, len).TrimEnd();
                    if (trimmed.Length == 0) continue;
                    var trimmedW = MeasureRunWidth(g, baseFont, trimmed, isPill);
                    if (tailRun.X + trimmedW + gap + ellipsisW <= textRight)
                    {
                        tailRun.Text = trimmed;
                        tailRun.Width = trimmedW;
                        runs.Add(new StyledRun { Op = "eq", Text = Ellipsis, X = tailRun.X + trimmedW + gap, Width = ellipsisW });
                        return;
                    }
                }
                runs.RemoveAt(runs.Count - 1);
            }
            runs.Add(new StyledRun { Op = "eq", Text = Ellipsis, X = textLeft, Width = ellipsisW });
        }

        private static string BadgeForKind(string kind)
        {
            switch (kind)
            {
                case "modified": return UiText.SummaryBadgeModified;
                case "added": return UiText.SummaryBadgeAdded;
                case "removed": return UiText.SummaryBadgeRemoved;
                case "commentAdded": return UiText.SummaryBadgeCommentAdded;
                case "commentResolved": return UiText.SummaryBadgeCommentResolved;
                case "commentRemoved": return UiText.SummaryBadgeCommentRemoved;
                default: return null;
            }
        }

        private static List<StyledRun> SliceSearchHits(DiffSpan[] spans, string query)
        {
            var runs = new List<StyledRun>();
            if (spans == null || spans.Length == 0) return runs;

            if (String.IsNullOrEmpty(query))
            {
                for (var i = 0; i < spans.Length; i++)
                {
                    var s = spans[i];
                    if (s != null && !String.IsNullOrEmpty(s.Text))
                        runs.Add(new StyledRun { Op = s.Op ?? "eq", Text = s.Text, SearchHit = false });
                }
                return runs;
            }

            var totalChars = 0;
            for (var i = 0; i < spans.Length; i++)
                if (spans[i] != null && spans[i].Text != null) totalChars += spans[i].Text.Length;
            if (totalChars == 0) return runs;

            var hits = new bool[totalChars];
            var fullBuilder = new StringBuilder(totalChars);
            var oldBuilder = new StringBuilder(totalChars);
            var oldMap = new List<int>(totalChars);
            var newBuilder = new StringBuilder(totalChars);
            var newMap = new List<int>(totalChars);

            var globalIdx = 0;
            for (var i = 0; i < spans.Length; i++)
            {
                var s = spans[i];
                if (s == null || String.IsNullOrEmpty(s.Text)) continue;
                var op = s.Op ?? "eq";
                for (var c = 0; c < s.Text.Length; c++)
                {
                    var ch = s.Text[c];
                    fullBuilder.Append(ch);
                    if (op != "ins") { oldBuilder.Append(ch); oldMap.Add(globalIdx); }
                    if (op != "del") { newBuilder.Append(ch); newMap.Add(globalIdx); }
                    globalIdx++;
                }
            }

            MarkMatches(fullBuilder.ToString(), query, null, hits);
            MarkMatches(oldBuilder.ToString(), query, oldMap, hits);
            MarkMatches(newBuilder.ToString(), query, newMap, hits);

            var cursor = 0;
            for (var i = 0; i < spans.Length; i++)
            {
                var s = spans[i];
                if (s == null || String.IsNullOrEmpty(s.Text)) continue;
                var op = s.Op ?? "eq";
                var text = s.Text;
                var segStart = 0;
                while (segStart < text.Length)
                {
                    var flag = hits[cursor + segStart];
                    var segEnd = segStart + 1;
                    while (segEnd < text.Length && hits[cursor + segEnd] == flag) segEnd++;
                    runs.Add(new StyledRun
                    {
                        Op = op,
                        Text = text.Substring(segStart, segEnd - segStart),
                        SearchHit = flag
                    });
                    segStart = segEnd;
                }
                cursor += text.Length;
            }
            return runs;
        }

        private static void MarkMatches(string haystack, string needle, List<int> indexMap, bool[] hits)
        {
            if (String.IsNullOrEmpty(haystack) || String.IsNullOrEmpty(needle)) return;
            var pos = 0;
            while (pos <= haystack.Length - needle.Length)
            {
                var found = haystack.IndexOf(needle, pos, StringComparison.OrdinalIgnoreCase);
                if (found < 0) break;
                for (var k = 0; k < needle.Length; k++)
                {
                    var target = indexMap == null ? (found + k) : indexMap[found + k];
                    hits[target] = true;
                }
                pos = found + Math.Max(1, needle.Length);
            }
        }

        private static void WrapSegmentsIntoLines(Graphics g, Font font, List<StyledRun> segments,
            int textLeft, int firstLineOffset, int maxTextWidth, int startY, int lineHeight, List<LayoutLine> lines, int firstLineRightInset = 0)
        {
            var currentLine = new LayoutLine { Y = startY };
            var lineStartX = textLeft + firstLineOffset;
            var lineLimitX = textLeft + Math.Max(40, maxTextWidth - firstLineRightInset);
            var x = lineStartX;

            Action flushLine = () =>
            {
                lines.Add(currentLine);
                currentLine = new LayoutLine { Y = startY + lines.Count * lineHeight };
                lineStartX = textLeft;
                lineLimitX = textLeft + maxTextWidth;
                x = textLeft;
            };

            for (var sIdx = 0; sIdx < segments.Count; sIdx++)
            {
                var seg = segments[sIdx];
                if (seg == null || String.IsNullOrEmpty(seg.Text)) continue;
                var isPill = seg.Op == "del" || seg.Op == "ins" || seg.SearchHit;
                var tokens = SplitWrapUnits(seg.Text);

                for (var tIdx = 0; tIdx < tokens.Count; tIdx++)
                {
                    var token = tokens[tIdx];
                    if (token == "\n")
                    {
                        flushLine();
                        continue;
                    }

                    var lastRun = currentLine.Runs.Count > 0 ? currentLine.Runs[currentLine.Runs.Count - 1] : null;
                    var canMerge = lastRun != null && lastRun.Op == seg.Op && lastRun.SearchHit == seg.SearchHit;
                    if (canMerge)
                    {
                        var candidateText = lastRun.Text + token;
                        var candidateW = MeasureRunWidth(g, font, candidateText, isPill);
                        if (lastRun.X + candidateW <= lineLimitX)
                        {
                            lastRun.Text = candidateText;
                            lastRun.Width = candidateW;
                            x = lastRun.X + candidateW + (isPill ? 1 : 0);
                            continue;
                        }
                    }

                    var tokenW = MeasureRunWidth(g, font, token, isPill);
                    if (x > lineStartX && x + tokenW > lineLimitX)
                    {
                        flushLine();
                    }

                    // If a single long ASCII/URL token is wider than a full line, split character-by-character.
                    if (token.Length > 1 && x + tokenW > lineLimitX)
                    {
                        for (var c = 0; c < token.Length; c++)
                        {
                            var chStr = token.Substring(c, 1);
                            var curLast = currentLine.Runs.Count > 0 ? currentLine.Runs[currentLine.Runs.Count - 1] : null;
                            if (curLast != null && curLast.Op == seg.Op && curLast.SearchHit == seg.SearchHit)
                            {
                                var cand = curLast.Text + chStr;
                                var candW = MeasureRunWidth(g, font, cand, isPill);
                                if (curLast.X + candW <= lineLimitX)
                                {
                                    curLast.Text = cand;
                                    curLast.Width = candW;
                                    x = curLast.X + candW + (isPill ? 1 : 0);
                                    continue;
                                }
                            }
                            var chW = MeasureRunWidth(g, font, chStr, isPill);
                            if (x > lineStartX && x + chW > lineLimitX)
                                flushLine();
                            currentLine.Runs.Add(new StyledRun
                            {
                                Op = seg.Op,
                                Text = chStr,
                                SearchHit = seg.SearchHit,
                                X = x,
                                Width = chW
                            });
                            x += chW + (isPill ? 1 : 0);
                        }
                        continue;
                    }

                    currentLine.Runs.Add(new StyledRun
                    {
                        Op = seg.Op,
                        Text = token,
                        SearchHit = seg.SearchHit,
                        X = x,
                        Width = tokenW
                    });
                    x += tokenW + (isPill ? 1 : 0);
                }
            }

            if (currentLine.Runs.Count > 0 || lines.Count == 0)
                lines.Add(currentLine);
        }

        private static int MeasureRunWidth(Graphics g, Font font, string text, bool isPill)
        {
            var raw = TextRenderer.MeasureText(g, text, font, Size.Empty, MeasureFlags).Width;
            return raw + (isPill ? 4 : 0);
        }

        private static List<string> SplitWrapUnits(string text)
        {
            var units = new List<string>();
            if (String.IsNullOrEmpty(text)) return units;
            var i = 0;
            while (i < text.Length)
            {
                var ch = text[i];
                if (ch == '\r') { i++; continue; }
                if (ch == '\n') { units.Add("\n"); i++; continue; }
                if (ch <= 0x7F && !Char.IsWhiteSpace(ch))
                {
                    var start = i;
                    while (i < text.Length && text[i] <= 0x7F && !Char.IsWhiteSpace(text[i]) && (i - start) < 28)
                    {
                        i++;
                        if (text[i - 1] == '/' || text[i - 1] == '-' || text[i - 1] == '_' || text[i - 1] == '?' || text[i - 1] == '&')
                            break;
                    }
                    units.Add(text.Substring(start, i - start));
                    continue;
                }
                if (Char.IsHighSurrogate(ch) && i + 1 < text.Length && Char.IsLowSurrogate(text[i + 1]))
                {
                    units.Add(text.Substring(i, 2));
                    i += 2;
                    continue;
                }
                units.Add(text.Substring(i, 1));
                i++;
            }
            return units;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            EnsureLayout();
            var theme = PaneTheme.Current();
            var highContrast = SystemInformation.HighContrast;
            var canvasBg = highContrast ? SystemColors.Window : (theme.IsDark ? Color.FromArgb(26, 26, 26) : Color.FromArgb(248, 250, 253));
            using (var bgBrush = new SolidBrush(canvasBg))
                e.Graphics.FillRectangle(bgBrush, ClientRectangle);

            var baseFont = Font ?? DialogLayout.UiFont;
            if (filteredBlocks.Length == 0)
            {
                var emptyRect = new Rectangle(16, 16, Math.Max(40, ClientSize.Width - 32), Math.Max(40, ClientSize.Height - 32));
                TextRenderer.DrawText(e.Graphics, UiText.SummaryNoMatches, baseFont, emptyRect, highContrast ? SystemColors.GrayText : theme.MutedInk,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                return;
            }

            var scrollY = AutoScrollPosition.Y;
            var viewHeight = ClientSize.Height;

            var delPillBg = highContrast ? SystemColors.Window : (theme.IsDark ? Color.FromArgb(92, 38, 40) : Color.FromArgb(255, 226, 224));
            var delPillFg = highContrast ? SystemColors.WindowText : (theme.IsDark ? Color.FromArgb(255, 154, 150) : Color.FromArgb(180, 35, 28));
            var insPillBg = highContrast ? SystemColors.Highlight : (theme.IsDark ? Color.FromArgb(32, 82, 50) : Color.FromArgb(214, 245, 225));
            var insPillFg = highContrast ? SystemColors.HighlightText : (theme.IsDark ? Color.FromArgb(126, 231, 162) : Color.FromArgb(20, 118, 56));
            var hitBg = highContrast ? SystemColors.Highlight : (theme.IsDark ? Color.FromArgb(138, 98, 18) : Color.FromArgb(255, 230, 118));
            var hitBorder = highContrast ? SystemColors.HighlightText : (theme.IsDark ? Color.FromArgb(230, 178, 60) : Color.FromArgb(224, 168, 24));
            var hitFg = highContrast ? SystemColors.HighlightText : (theme.IsDark ? Color.FromArgb(255, 246, 210) : Color.FromArgb(31, 42, 57));

            for (var i = 0; i < cards.Count; i++)
            {
                var card = cards[i];
                var topBound = card.SectionHeader != null ? card.SectionY : card.CardBounds.Top;
                if (card.CardBounds.Bottom + scrollY < -10) continue;
                if (topBound + scrollY > viewHeight + 10) break;

                if (card.SectionHeader != null)
                {
                    var secRect = new Rectangle(card.CardBounds.Left + 2, card.SectionY + scrollY, card.CardBounds.Width - 4, card.SectionHeight);
                    if (card.SectionSearchHit)
                    {
                        var secTextW = TextRenderer.MeasureText(e.Graphics, card.SectionHeader, sectionFont, Size.Empty, MeasureFlags).Width + 8;
                        using (var hb = new SolidBrush(hitBg))
                            e.Graphics.FillRectangle(hb, secRect.Left, secRect.Top + 2, Math.Min(secRect.Width, secTextW), sectionFont.Height + 4);
                    }
                    TextRenderer.DrawText(e.Graphics, card.SectionHeader, sectionFont, secRect,
                        card.SectionSearchHit ? hitFg : theme.Accent,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                }

                var rect = new Rectangle(card.CardBounds.X, card.CardBounds.Y + scrollY, card.CardBounds.Width, card.CardBounds.Height);
                Color cardBg, cardBorder, stripeColor, badgeBg, badgeFg;
                ResolveCardColors(theme, card.Block.Kind, out cardBg, out cardBorder, out stripeColor, out badgeBg, out badgeFg);
                var isHovered = jumpEnabled && i == hoveredCardIndex && DiffNavigation.CanJump(card.Block);
                var isActive = jumpEnabled && i == activeCardIndex && DiffNavigation.CanJump(card.Block);

                if (isHovered)
                    cardBg = theme.IsDark ? Color.FromArgb(Math.Min(255, cardBg.R + 10), Math.Min(255, cardBg.G + 12), Math.Min(255, cardBg.B + 16))
                        : Color.FromArgb(Math.Max(0, cardBg.R - 6), Math.Max(0, cardBg.G - 3), cardBg.B);
                if (isHovered || isActive) cardBorder = theme.Accent;

                using (var cb = new SolidBrush(cardBg))
                    e.Graphics.FillRectangle(cb, rect);
                using (var cp = new Pen(cardBorder, isActive ? 1.5f : 1f))
                    e.Graphics.DrawRectangle(cp, rect.X, rect.Y, Math.Max(0, rect.Width - 1), Math.Max(0, rect.Height - 1));
                if (card.Block.Kind != "note")
                {
                    using (var sb = new SolidBrush(stripeColor))
                        e.Graphics.FillRectangle(sb, rect.X, rect.Y, 3, rect.Height);
                }

                if (!String.IsNullOrEmpty(card.BadgeText))
                {
                    var bRect = new Rectangle(card.BadgeBounds.X, card.BadgeBounds.Y + scrollY, card.BadgeBounds.Width, card.BadgeBounds.Height);
                    using (var bb = new SolidBrush(badgeBg))
                        e.Graphics.FillRectangle(bb, bRect);
                    TextRenderer.DrawText(e.Graphics, card.BadgeText, badgeFont, bRect, badgeFg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                }

                if (!String.IsNullOrEmpty(card.PageText) && card.PageBounds.Width > 0 && card.PageBounds.Height > 0)
                {
                    var pgRect = new Rectangle(card.PageBounds.X, card.PageBounds.Y + scrollY, card.PageBounds.Width, card.PageBounds.Height);
                    var pgBg = card.PageSearchHit ? hitBg : (theme.IsDark ? Color.FromArgb(48, 52, 60) : Color.FromArgb(236, 240, 246));
                    var pgBorder = card.PageSearchHit ? hitBorder : (theme.IsDark ? Color.FromArgb(74, 80, 92) : Color.FromArgb(212, 220, 232));
                    var pgFg = card.PageSearchHit ? hitFg : theme.MutedInk;
                    if (SystemInformation.HighContrast)
                    {
                        pgBg = card.PageSearchHit ? SystemColors.Highlight : SystemColors.Window;
                        pgBorder = SystemColors.WindowText;
                        pgFg = card.PageSearchHit ? SystemColors.HighlightText : SystemColors.GrayText;
                    }
                    using (var pgb = new SolidBrush(pgBg))
                        e.Graphics.FillRectangle(pgb, pgRect);
                    using (var pgp = new Pen(pgBorder))
                        e.Graphics.DrawRectangle(pgp, pgRect.X, pgRect.Y, Math.Max(0, pgRect.Width - 1), Math.Max(0, pgRect.Height - 1));
                    TextRenderer.DrawText(e.Graphics, card.PageText, badgeFont, pgRect, pgFg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                }

                for (var lIdx = 0; lIdx < card.Lines.Count; lIdx++)
                {
                    var line = card.Lines[lIdx];
                    var drawY = line.Y + scrollY;
                    if (drawY + baseFont.Height + 6 < 0 || drawY > viewHeight) continue;

                    for (var rIdx = 0; rIdx < line.Runs.Count; rIdx++)
                    {
                        var run = line.Runs[rIdx];
                        var isDel = run.Op == "del";
                        var isIns = run.Op == "ins";
                        var isPill = isDel || isIns || run.SearchHit;
                        var pillRect = new Rectangle(run.X, drawY, run.Width, baseFont.Height + 3);

                        if (isDel && card.Block.Kind == "modified")
                        {
                            using (var pb = new SolidBrush(run.SearchHit ? hitBg : delPillBg))
                                e.Graphics.FillRectangle(pb, pillRect);
                        }
                        else if (isIns && card.Block.Kind == "modified")
                        {
                            using (var pb = new SolidBrush(run.SearchHit ? hitBg : insPillBg))
                                e.Graphics.FillRectangle(pb, pillRect);
                        }
                        else if (run.SearchHit)
                        {
                            using (var pb = new SolidBrush(hitBg))
                                e.Graphics.FillRectangle(pb, pillRect);
                        }

                        if (run.SearchHit)
                        {
                            using (var hp = new Pen(hitBorder))
                                e.Graphics.DrawRectangle(hp, pillRect.X, pillRect.Y, Math.Max(0, pillRect.Width - 1), Math.Max(0, pillRect.Height - 1));
                        }

                        var textFg = run.SearchHit && !(isDel || isIns) ? hitFg
                            : isDel ? delPillFg
                            : isIns && card.Block.Kind == "modified" ? insPillFg
                            : card.Block.Kind == "note" ? theme.MutedInk
                            : theme.Ink;

                        var textX = run.X + (isPill ? 2 : 0);
                        TextRenderer.DrawText(e.Graphics, run.Text, baseFont, new Point(textX, drawY + 1), textFg, MeasureFlags);

                        if (isDel)
                        {
                            var strikeY = drawY + 1 + baseFont.Height / 2;
                            using (var sp = new Pen(delPillFg, 1f))
                                e.Graphics.DrawLine(sp, textX, strikeY, Math.Max(textX, run.X + run.Width - (isPill ? 3 : 1)), strikeY);
                        }
                    }
                }

                if (isHovered)
                {
                    var pillText = UiText.SummaryJumpAction;
                    var pw = TextRenderer.MeasureText(e.Graphics, pillText, badgeFont, Size.Empty, MeasureFlags).Width + 10;
                    var ph = badgeFont.Height + 4;
                    var pRect = new Rectangle(rect.Right - pw - 6, rect.Top + 6, pw, ph);
                    var pillBg = theme.IsDark ? Color.FromArgb(40, 68, 108) : Color.FromArgb(228, 239, 255);
                    using (var jbg = new SolidBrush(pillBg))
                        e.Graphics.FillRectangle(jbg, pRect);
                    using (var jbp = new Pen(theme.Accent))
                        e.Graphics.DrawRectangle(jbp, pRect.X, pRect.Y, Math.Max(0, pRect.Width - 1), Math.Max(0, pRect.Height - 1));
                    TextRenderer.DrawText(e.Graphics, pillText, badgeFont, pRect, theme.IsDark ? Color.FromArgb(165, 206, 255) : theme.Accent,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                }
            }
        }

        private static void ResolveCardColors(PaneTheme theme, string kind,
            out Color cardBg, out Color cardBorder, out Color stripeColor, out Color badgeBg, out Color badgeFg)
        {
            if (SystemInformation.HighContrast)
            {
                cardBg = SystemColors.Window;
                cardBorder = SystemColors.WindowText;
                stripeColor = SystemColors.Highlight;
                badgeBg = SystemColors.Highlight;
                badgeFg = SystemColors.HighlightText;
                return;
            }
            if (theme.IsDark)
            {
                cardBorder = Color.FromArgb(62, 62, 62);
                switch (kind)
                {
                    case "added":
                        cardBg = Color.FromArgb(27, 43, 33);
                        cardBorder = Color.FromArgb(42, 78, 54);
                        stripeColor = Color.FromArgb(74, 194, 118);
                        badgeBg = Color.FromArgb(34, 80, 50);
                        badgeFg = Color.FromArgb(126, 231, 162);
                        return;
                    case "removed":
                        cardBg = Color.FromArgb(45, 29, 31);
                        cardBorder = Color.FromArgb(82, 46, 48);
                        stripeColor = Color.FromArgb(240, 108, 104);
                        badgeBg = Color.FromArgb(88, 38, 40);
                        badgeFg = Color.FromArgb(255, 154, 150);
                        return;
                    case "commentAdded":
                    case "commentResolved":
                    case "commentRemoved":
                        cardBg = Color.FromArgb(35, 35, 35);
                        stripeColor = theme.CommentAccent;
                        badgeBg = Color.FromArgb(40, 62, 88);
                        badgeFg = Color.FromArgb(150, 200, 250);
                        return;
                    default:
                        cardBg = Color.FromArgb(35, 35, 35);
                        stripeColor = theme.Accent;
                        badgeBg = Color.FromArgb(44, 65, 94);
                        badgeFg = Color.FromArgb(148, 194, 255);
                        return;
                }
            }
            else
            {
                cardBorder = Color.FromArgb(220, 227, 236);
                switch (kind)
                {
                    case "added":
                        cardBg = Color.FromArgb(245, 252, 247);
                        cardBorder = Color.FromArgb(196, 232, 208);
                        stripeColor = Color.FromArgb(34, 139, 78);
                        badgeBg = Color.FromArgb(214, 245, 225);
                        badgeFg = Color.FromArgb(20, 118, 56);
                        return;
                    case "removed":
                        cardBg = Color.FromArgb(254, 246, 246);
                        cardBorder = Color.FromArgb(242, 205, 203);
                        stripeColor = Color.FromArgb(208, 56, 48);
                        badgeBg = Color.FromArgb(255, 226, 224);
                        badgeFg = Color.FromArgb(180, 35, 28);
                        return;
                    case "commentAdded":
                    case "commentResolved":
                    case "commentRemoved":
                        cardBg = Color.White;
                        stripeColor = theme.CommentAccent;
                        badgeBg = Color.FromArgb(228, 240, 254);
                        badgeFg = Color.FromArgb(35, 92, 168);
                        return;
                    default:
                        cardBg = Color.White;
                        stripeColor = theme.Accent;
                        badgeBg = Color.FromArgb(225, 237, 254);
                        badgeFg = theme.Accent;
                        return;
                }
            }
        }
    }
}
