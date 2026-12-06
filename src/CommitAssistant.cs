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
        internal string ApiKey { get; set; }
        internal string Style { get; set; } // "detailed" or "concise"

        internal bool IsLocalEndpoint
        {
            get { return CheckLocalEndpoint(BaseUrl); }
        }

        internal bool IsConfigured
        {
            get
            {
                if (String.IsNullOrWhiteSpace(BaseUrl) || String.IsNullOrWhiteSpace(Model)) return false;
                return IsLocalEndpoint || !String.IsNullOrWhiteSpace(ApiKey);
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

        internal static AiCommitSettings Load()
        {
            var settings = new AiCommitSettings { BaseUrl = "", Model = "", ApiKey = "", Style = "detailed" };
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RegistryPath, false))
                {
                    if (key == null) return settings;
                    settings.BaseUrl = (key.GetValue("BaseUrl") as string ?? "").Trim();
                    settings.Model = (key.GetValue("Model") as string ?? "").Trim();
                    var style = (key.GetValue("Style") as string ?? "detailed").Trim();
                    settings.Style = style == "concise" ? "concise" : "detailed";
                    var protectedKey = key.GetValue("ApiKeyProtected") as string;
                    if (!String.IsNullOrEmpty(protectedKey))
                        settings.ApiKey = UnprotectSecret(protectedKey);
                }
            }
            catch (Exception error)
            {
                AppPaths.LogError("load AI settings: " + error.Message);
            }
            return settings;
        }

        internal void Save()
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RegistryPath))
            {
                if (key == null) throw new InvalidOperationException("无法写入本机用户配置。");
                key.SetValue("BaseUrl", (BaseUrl ?? "").Trim(), RegistryValueKind.String);
                key.SetValue("Model", (Model ?? "").Trim(), RegistryValueKind.String);
                key.SetValue("Style", Style == "concise" ? "concise" : "detailed", RegistryValueKind.String);
                var rawKey = (ApiKey ?? "").Trim();
                if (String.IsNullOrEmpty(rawKey))
                    key.DeleteValue("ApiKeyProtected", false);
                else
                    key.SetValue("ApiKeyProtected", ProtectSecret(rawKey), RegistryValueKind.String);
            }
        }

        internal static void Clear()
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
                    throw new InvalidOperationException("无法使用 Windows 本机保护保存 API Key。");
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

        internal static async Task<string> TestConnectionAsync(AiCommitSettings settings, HttpClient client, CancellationToken cancellation)
        {
            if (settings == null || String.IsNullOrWhiteSpace(settings.BaseUrl))
                throw new InvalidOperationException("请先填写接口地址（Base URL）。");
            var endpoint = ResolveChatEndpoint(settings.BaseUrl);
            var model = (settings.Model ?? "").Trim();
            if (String.IsNullOrEmpty(model))
                throw new InvalidOperationException("请先填写模型名称。");
            var isLocal = AiCommitSettings.CheckLocalEndpoint(settings.BaseUrl);
            if (!isLocal && String.IsNullOrWhiteSpace(settings.ApiKey))
                throw new InvalidOperationException("远程接口需要填写 API Key；本机 Ollama 可留空。");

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
                                throw new InvalidOperationException("API Key 无效或无权访问该模型（HTTP " + code + "），请检查密钥与余额。");
                            if (code == 404)
                                throw new InvalidOperationException("接口地址或模型名称不存在（HTTP 404），请核对 Base URL 与模型名。");
                            if (code == 429)
                                throw new InvalidOperationException("接口限流或额度不足（HTTP 429），请稍后重试。");
                            Dictionary<string, object> parsed = null;
                            try { parsed = Json.Parse(raw); }
                            catch (InvalidOperationException) { parsed = null; }
                            var apiError = ExtractApiError(parsed);
                            throw new InvalidOperationException(String.IsNullOrEmpty(apiError)
                                ? "AI 接口返回错误（HTTP " + code + "）。请检查接口地址、模型名称与 API Key。"
                                : UiText.Format(UiText.AiApiError, apiError));
                        }
                        return String.Format("连接成功（{0} ms · 模型 {1} 可用）", watch.ElapsedMilliseconds, model);
                    }
                }
            }
            catch (HttpRequestException)
            {
                throw new InvalidOperationException(isLocal
                    ? "无法连接本机模型服务，请确认 Ollama / LM Studio 已启动并监听对应端口。"
                    : "无法连接该接口地址，请检查网络、代理设置或 Base URL 是否正确。");
            }
            catch (TaskCanceledException)
            {
                if (cancellation.IsCancellationRequested) throw;
                throw new InvalidOperationException("连接超时，请检查网络或代理设置后重试。");
            }
        }

        internal static Task<CommitSuggestion> GenerateAsync(DiffSummary diff, string documentName, CancellationToken cancellation)
        {
            return GenerateAsync(diff, documentName, AiCommitSettings.Load(), SharedHttp, cancellation);
        }

        internal static async Task<CommitSuggestion> GenerateAsync(DiffSummary diff, string documentName,
            AiCommitSettings settings, HttpClient client, CancellationToken cancellation)
        {
            if (diff == null) throw new InvalidOperationException("未能获取文档改动摘要。");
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
                            ? "AI 接口返回错误（HTTP " + (int)response.StatusCode + "）。请检查接口地址、模型名称与 API Key。"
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
                throw new InvalidOperationException("AI 接口地址无效，请输入 http:// 或 https:// 开头的地址。");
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

    internal sealed class AiSettingsDialog : Form
    {
        private readonly ComboBox presetPicker = new ThemedComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top, AccessibleName = UiText.AiPreset };
        private readonly TextBox baseUrlBox = new TextBox { Dock = DockStyle.Top, MaxLength = 400, AccessibleName = UiText.AiBaseUrl };
        private readonly TextBox modelBox = new TextBox { Dock = DockStyle.Top, MaxLength = 150, AccessibleName = UiText.AiModel };
        private readonly TextBox apiKeyBox = new TextBox { Name = "apiKey", Dock = DockStyle.Fill, MaxLength = 400, UseSystemPasswordChar = true, AccessibleName = "API Key" };
        private readonly CheckBox showKey = new CheckBox { Name = "showApiKey", Text = "显示", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(8, 3, 0, 0) };
        private readonly ComboBox stylePicker = new ThemedComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top, AccessibleName = UiText.AiStyle };
        private readonly Label testStatus = new Label
        {
            Name = "aiTestStatus", AutoSize = true, Margin = new Padding(0, 6, 0, 0), Visible = false
        };
        private Button testButton;
        private CancellationTokenSource testCancel;
        private bool applyingPreset;

        internal AiCommitSettings Settings { get; private set; }
        internal bool Cleared { get; private set; }

        internal AiSettingsDialog(AiCommitSettings current)
        {
            current = current ?? new AiCommitSettings();
            Text = "WordGit · AI 提交摘要设置";
            Font = DialogLayout.UiFont;
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;

            var width = DialogLayout.ScaleWidth(560, Font);
            ClientSize = new Size(width, 380);
            MinimumSize = new Size(Math.Min(width, DialogLayout.ScaleWidth(460, Font)), 320);

            var layout = DialogLayout.Stack(12);
            layout.Dock = DockStyle.Top;
            layout.AutoSize = true;
            layout.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var r = 0; r < 12; r++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            var intro = DialogLayout.Label("接入任意 OpenAI 兼容接口（DeepSeek、通义千问、智谱、OpenAI 或本地 Ollama），提交时自动根据文档改动生成中文说明。");
            layout.Controls.Add(intro, 0, 0);

            layout.Controls.Add(DialogLayout.Label(UiText.AiPreset), 0, 1);
            foreach (var preset in AiCommitSettings.Presets) presetPicker.Items.Add(preset);
            layout.Controls.Add(presetPicker, 0, 2);

            layout.Controls.Add(DialogLayout.Label("接口地址（Base URL）"), 0, 3);
            baseUrlBox.Text = current.BaseUrl ?? "";
            layout.Controls.Add(baseUrlBox, 0, 4);

            layout.Controls.Add(DialogLayout.Label(UiText.AiModel), 0, 5);
            modelBox.Text = current.Model ?? "";
            layout.Controls.Add(modelBox, 0, 6);

            layout.Controls.Add(DialogLayout.Label("API Key（本地 Ollama 可留空）"), 0, 7);
            var keyRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
            keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            apiKeyBox.Text = current.ApiKey ?? "";
            showKey.CheckedChanged += (sender, args) => apiKeyBox.UseSystemPasswordChar = !showKey.Checked;
            keyRow.Controls.Add(apiKeyBox, 0, 0);
            keyRow.Controls.Add(showKey, 1, 0);
            layout.Controls.Add(keyRow, 0, 8);

            layout.Controls.Add(DialogLayout.Label(UiText.AiStyle), 0, 9);
            stylePicker.Items.Add(UiText.AiStyleDetailed);
            stylePicker.Items.Add(UiText.AiStyleConcise);
            stylePicker.SelectedIndex = current.Style == "concise" ? 1 : 0;
            layout.Controls.Add(stylePicker, 0, 10);

            var bottom = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1, RowCount = 3, Margin = new Padding(0, 6, 0, 0) };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var privacy = DialogLayout.Label("隐私说明：仅在点击「AI 生成」时发送本次变更的精简文字片段；API Key 仅以 Windows 本机加密保存在当前用户下，不会写入文档仓库。");
            DialogTheme.MarkMuted(privacy);
            bottom.Controls.Add(privacy, 0, 0);
            DialogTheme.MarkMuted(testStatus);
            bottom.Controls.Add(testStatus, 0, 1);

            var actionRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 10, 0, 0) };
            actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            var leftButtons = DialogLayout.Buttons(false);
            leftButtons.Margin = new Padding(0);
            var clearButton = DialogLayout.Button(UiText.AiClear);
            clearButton.Name = "clearAiSettings";
            clearButton.Margin = new Padding(0, 0, 6, 4);
            clearButton.Click += (sender, args) =>
            {
                Cleared = true;
                Settings = new AiCommitSettings { BaseUrl = "", Model = "", ApiKey = "", Style = "detailed" };
                DialogResult = DialogResult.OK;
            };
            testButton = DialogLayout.Button("测试连接");
            testButton.Name = "testAiConnection";
            testButton.Margin = new Padding(0, 0, 6, 4);
            testButton.Click += (sender, args) => RunConnectionTestAsync();
            leftButtons.Controls.Add(clearButton);
            leftButtons.Controls.Add(testButton);
            actionRow.Controls.Add(leftButtons, 0, 0);

            var rightButtons = DialogLayout.Buttons(true);
            rightButtons.Margin = new Padding(0);
            var cancel = DialogLayout.Button(UiText.CommonCancel);
            cancel.DialogResult = DialogResult.Cancel;
            var save = DialogLayout.Button("保存");
            save.Click += (sender, args) => Accept();
            rightButtons.Controls.Add(cancel);
            rightButtons.Controls.Add(save);
            actionRow.Controls.Add(rightButtons, 1, 0);
            bottom.Controls.Add(actionRow, 0, 2);
            layout.Controls.Add(bottom, 0, 11);

            CancelButton = cancel;
            AcceptButton = save;
            FormClosed += (sender, args) =>
            {
                if (testCancel != null) { testCancel.Cancel(); testCancel.Dispose(); testCancel = null; }
            };

            presetPicker.SelectedIndex = MatchPresetIndex(current.BaseUrl);
            presetPicker.SelectedIndexChanged += (sender, args) =>
            {
                if (applyingPreset) return;
                var preset = presetPicker.SelectedItem as AiPreset;
                if (preset == null || String.IsNullOrEmpty(preset.BaseUrl)) return;
                applyingPreset = true;
                try
                {
                    baseUrlBox.Text = preset.BaseUrl;
                    modelBox.Text = preset.Model;
                }
                finally { applyingPreset = false; }
            };

            DialogLayout.UseCrispText(this);
            DialogLayout.FitContentHeight(this, layout, wrapWidth =>
            {
                intro.MaximumSize = new Size(wrapWidth, 0);
                privacy.MaximumSize = new Size(wrapWidth, 0);
                testStatus.MaximumSize = new Size(wrapWidth, 0);
            });
        }

        private async void RunConnectionTestAsync()
        {
            if (testCancel != null) { testCancel.Cancel(); testCancel.Dispose(); }
            testCancel = new CancellationTokenSource();
            var token = testCancel.Token;
            var candidate = new AiCommitSettings
            {
                BaseUrl = baseUrlBox.Text.Trim(),
                Model = modelBox.Text.Trim(),
                ApiKey = apiKeyBox.Text.Trim(),
                Style = stylePicker.SelectedIndex == 1 ? "concise" : "detailed"
            };
            testButton.Enabled = false;
            testButton.Text = "测试中…";
            var theme = PaneTheme.Current();
            testStatus.ForeColor = theme.MutedInk;
            testStatus.Text = "正在向接口发送轻量连通性测试…";
            testStatus.Visible = true;
            try
            {
                var ok = await CommitAssistant.TestConnectionAsync(candidate, token);
                if (IsDisposed) return;
                testStatus.ForeColor = PaneTheme.Current().CleanInk;
                testStatus.Text = "✓ " + ok;
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (IsDisposed) return;
                testStatus.ForeColor = PaneTheme.Current().ErrorInk;
                testStatus.Text = "✕ " + error.Message;
            }
            finally
            {
                if (!IsDisposed)
                {
                    testButton.Enabled = true;
                    testButton.Text = "测试连接";
                }
            }
        }

        private static int MatchPresetIndex(string baseUrl)
        {
            var trimmed = (baseUrl ?? "").Trim().TrimEnd('/');
            for (var i = 0; i < AiCommitSettings.Presets.Length - 1; i++)
            {
                if (String.Equals(AiCommitSettings.Presets[i].BaseUrl, trimmed, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return String.IsNullOrEmpty(trimmed) ? 0 : AiCommitSettings.Presets.Length - 1;
        }

        private void Accept()
        {
            var url = baseUrlBox.Text.Trim();
            var model = modelBox.Text.Trim();
            var key = apiKeyBox.Text.Trim();
            if (String.IsNullOrEmpty(url))
            {
                ThemedMessageBox.Show(this, "请填写接口地址（Base URL）。如需仅用本地规则摘要，可点击「清除配置」。",
                    "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                baseUrlBox.Focus();
                return;
            }
            try { CommitAssistant.ResolveChatEndpoint(url); }
            catch (InvalidOperationException error)
            {
                ThemedMessageBox.Show(this, error.Message, "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                baseUrlBox.Focus();
                return;
            }
            if (String.IsNullOrEmpty(model))
            {
                ThemedMessageBox.Show(this, "请填写模型名称（例如 deepseek-chat、qwen-plus 或 qwen2.5:7b）。",
                    "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                modelBox.Focus();
                return;
            }
            if (!AiCommitSettings.CheckLocalEndpoint(url) && String.IsNullOrEmpty(key))
            {
                ThemedMessageBox.Show(this, "远程接口需要填写 API Key；若使用本机 Ollama / LM Studio，接口地址请填 http://localhost:11434/v1。",
                    "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                apiKeyBox.Focus();
                return;
            }
            Settings = new AiCommitSettings
            {
                BaseUrl = url,
                Model = model,
                ApiKey = key,
                Style = stylePicker.SelectedIndex == 1 ? "concise" : "detailed"
            };
            DialogResult = DialogResult.OK;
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
