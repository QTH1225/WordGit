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
        // Renders the kernel's `view` of version/diff-summary: title, heading, suggested subject and text.
        internal DiffSummaryDialog(DiffSummary summary)
        {
            Text = summary.Title;
            Font = DialogLayout.UiFont;
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;

            var width = DialogLayout.ScaleWidth(640, Font);
            ClientSize = new Size(width, DialogLayout.ScaleWidth(440, Font));
            MinimumSize = new Size(Math.Min(width, DialogLayout.ScaleWidth(480, Font)), 320);

            var layout = DialogLayout.Stack(4);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            var heading = DialogLayout.Label(summary.Heading);
            heading.Name = "summaryHeading";
            heading.Font = new Font(Font, FontStyle.Bold);
            heading.AutoEllipsis = true;
            heading.AutoSize = false;
            heading.Dock = DockStyle.Fill;
            heading.Height = Font.Height + 8;
            layout.Controls.Add(heading, 0, 0);

            var subtitle = DialogLayout.Label(summary.Subtitle);
            subtitle.Name = "summarySubtitle";
            DialogTheme.MarkMuted(subtitle);
            layout.Controls.Add(subtitle, 0, 1);

            var content = new TextBox
            {
                Name = "summaryText",
                ReadOnly = true,
                Multiline = true,
                WordWrap = true,
                ScrollBars = ScrollBars.Vertical,
                TabStop = false,
                Dock = DockStyle.Fill,
                BackColor = SystemColors.Window,
                ForeColor = SystemColors.WindowText,
                Text = summary.Text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine),
                AccessibleName = UiText.SummaryContentName
            };
            layout.Controls.Add(content, 0, 2);

            var actions = DialogLayout.Buttons(true);
            var close = DialogLayout.Button(UiText.CommonClose);
            close.DialogResult = DialogResult.Cancel;
            var copy = DialogLayout.Button(UiText.SummaryCopy);
            copy.Click += (sender, args) =>
            {
                try
                {
                    Clipboard.SetText(content.Text);
                    copy.Text = UiText.SummaryCopied;
                }
                catch (ExternalException) { }
            };
            actions.Controls.Add(close);
            actions.Controls.Add(copy);
            layout.Controls.Add(actions, 0, 3);
            CancelButton = close;
            AcceptButton = close;
            ActiveControl = close;
            DialogLayout.UseCrispText(this);
            Shown += (sender, args) => content.SelectionLength = 0;
        }
    }
}
