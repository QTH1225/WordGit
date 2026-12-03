using System;
using System.Collections.Generic;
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
            new AiPreset("通义千问 (Qwen)", "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus", true),
            new AiPreset("智谱 GLM", "https://open.bigmodel.cn/api/paas/v4", "glm-4-flash", true),
            new AiPreset("OpenAI", "https://api.openai.com/v1", "gpt-4o-mini", true),
            new AiPreset("Ollama（本地离线）", "http://localhost:11434/v1", "qwen2.5:7b", false),
            new AiPreset("自定义 OpenAI 兼容接口", "", "", true),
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
                    StatusNote = "当前文档与最新提交完全一致，没有可摘要的改动。"
                };
            }

            if (settings == null || !settings.IsConfigured)
            {
                return new CommitSuggestion
                {
                    Subject = !diff.HasHead ? "文档初始化" : (diff.SuggestedSubject ?? ""),
                    Body = diff.SuggestedBody ?? "",
                    UsedAi = false,
                    StatusNote = "已按本地改动生成；点击「AI 设置…」可接入大模型。"
                };
            }

            var endpoint = ResolveChatEndpoint(settings.BaseUrl);
            var initialCommit = !diff.HasHead;
            var concise = !initialCommit && settings.Style == "concise";
            var systemPrompt = initialCommit
                ? "你是 Word 文档版本管理助手。当前为文档的首次提交。第一行提交标题固定写「文档初始化」；空一行后，用 2-4 条以「- 」开头的简短中文要点，结合提供的目录结构与正文节选概括现有文档的主题与核心内容。不要编造未出现的内容。"
                : (concise
                    ? "你是 Word 文档版本管理助手。请根据提供的文档改动摘要，只输出一行简洁准确的中文提交标题（不超过 30 字，不要加引号、句号、Markdown 标记或任何前缀），不要编造未出现的修改。"
                    : "你是 Word 文档版本管理助手。请根据提供的文档改动摘要，生成简洁准确的中文提交说明。第一行为提交标题（不超过 30 字，不要加引号、编号、Markdown 标记或「标题：」前缀）；若有实质内容变化，空一行后用 2-4 条以「- 」开头的简短要点概括关键修改。不要编造未出现的修改。");

            var userPrompt = new StringBuilder();
            if (!String.IsNullOrWhiteSpace(documentName))
                userPrompt.AppendLine("文档：" + documentName);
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
                            : "AI 接口错误：" + apiError);
                    }

                    var rawContent = ExtractChoiceContent(parsed);
                    if (String.IsNullOrWhiteSpace(rawContent))
                        throw new InvalidOperationException("AI 接口未返回有效文本内容。");

                    var suggestion = ParseSuggestion(rawContent, concise);
                    if (initialCommit)
                    {
                        if (String.IsNullOrWhiteSpace(suggestion.Body) &&
                            !String.IsNullOrWhiteSpace(suggestion.Subject) &&
                            suggestion.Subject != "文档初始化")
                            suggestion.Body = "- " + suggestion.Subject;
                        suggestion.Subject = "文档初始化";
                        if (String.IsNullOrWhiteSpace(suggestion.Body))
                            suggestion.Body = diff.SuggestedBody ?? "";
                    }
                    suggestion.UsedAi = true;
                    suggestion.StatusNote = "已由 " + settings.Model.Trim() + " 生成，可编辑后提交。";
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
                throw new InvalidOperationException("AI 返回的提交说明为空。");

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
        private readonly ComboBox presetPicker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top, AccessibleName = "服务预设" };
        private readonly TextBox baseUrlBox = new TextBox { Dock = DockStyle.Top, MaxLength = 400, AccessibleName = "接口地址" };
        private readonly TextBox modelBox = new TextBox { Dock = DockStyle.Top, MaxLength = 150, AccessibleName = "模型名称" };
        private readonly TextBox apiKeyBox = new TextBox { Name = "apiKey", Dock = DockStyle.Fill, MaxLength = 400, UseSystemPasswordChar = true, AccessibleName = "API Key" };
        private readonly CheckBox showKey = new CheckBox { Name = "showApiKey", Text = "显示", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(8, 3, 0, 0) };
        private readonly ComboBox stylePicker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top, AccessibleName = "生成风格" };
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

            layout.Controls.Add(DialogLayout.Label("服务预设"), 0, 1);
            foreach (var preset in AiCommitSettings.Presets) presetPicker.Items.Add(preset);
            layout.Controls.Add(presetPicker, 0, 2);

            layout.Controls.Add(DialogLayout.Label("接口地址（Base URL）"), 0, 3);
            baseUrlBox.Text = current.BaseUrl ?? "";
            layout.Controls.Add(baseUrlBox, 0, 4);

            layout.Controls.Add(DialogLayout.Label("模型名称"), 0, 5);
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

            layout.Controls.Add(DialogLayout.Label("生成风格"), 0, 9);
            stylePicker.Items.Add("标题 + 简短要点（推荐）");
            stylePicker.Items.Add("仅生成简洁标题");
            stylePicker.SelectedIndex = current.Style == "concise" ? 1 : 0;
            layout.Controls.Add(stylePicker, 0, 10);

            var bottom = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1, RowCount = 2, Margin = new Padding(0, 6, 0, 0) };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var privacy = DialogLayout.Label("隐私说明：仅在点击「AI 生成」时发送本次变更的精简文字片段；API Key 仅以 Windows 本机加密保存在当前用户下，不会写入文档仓库。");
            privacy.ForeColor = SystemColors.GrayText;
            bottom.Controls.Add(privacy, 0, 0);

            var actionRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 10, 0, 0) };
            actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            var clearButton = DialogLayout.Button("清除配置");
            clearButton.Name = "clearAiSettings";
            clearButton.Margin = new Padding(0, 0, 8, 4);
            clearButton.Click += (sender, args) =>
            {
                Cleared = true;
                Settings = new AiCommitSettings { BaseUrl = "", Model = "", ApiKey = "", Style = "detailed" };
                DialogResult = DialogResult.OK;
            };
            actionRow.Controls.Add(clearButton, 0, 0);

            var rightButtons = DialogLayout.Buttons(true);
            rightButtons.Margin = new Padding(0);
            var cancel = DialogLayout.Button("取消");
            cancel.DialogResult = DialogResult.Cancel;
            var save = DialogLayout.Button("保存");
            save.Click += (sender, args) => Accept();
            rightButtons.Controls.Add(cancel);
            rightButtons.Controls.Add(save);
            actionRow.Controls.Add(rightButtons, 1, 0);
            bottom.Controls.Add(actionRow, 0, 1);
            layout.Controls.Add(bottom, 0, 11);

            CancelButton = cancel;
            AcceptButton = save;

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
            });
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
                MessageBox.Show(this, "请填写接口地址（Base URL）。如需仅用本地规则摘要，可点击「清除配置」。",
                    "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                baseUrlBox.Focus();
                return;
            }
            try { CommitAssistant.ResolveChatEndpoint(url); }
            catch (InvalidOperationException error)
            {
                MessageBox.Show(this, error.Message, "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                baseUrlBox.Focus();
                return;
            }
            if (String.IsNullOrEmpty(model))
            {
                MessageBox.Show(this, "请填写模型名称（例如 deepseek-chat、qwen-plus 或 qwen2.5:7b）。",
                    "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                modelBox.Focus();
                return;
            }
            if (!AiCommitSettings.CheckLocalEndpoint(url) && String.IsNullOrEmpty(key))
            {
                MessageBox.Show(this, "远程接口需要填写 API Key；若使用本机 Ollama / LM Studio，接口地址请填 http://localhost:11434/v1。",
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
        internal DiffSummaryDialog(string title, DiffSummary summary)
        {
            Text = "WordGit · 变更摘要";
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

            var heading = DialogLayout.Label(title);
            heading.Font = new Font(Font, FontStyle.Bold);
            heading.AutoEllipsis = true;
            heading.AutoSize = false;
            heading.Dock = DockStyle.Fill;
            heading.Height = Font.Height + 8;
            layout.Controls.Add(heading, 0, 0);

            var subtitleText = summary == null ? "" :
                (String.IsNullOrEmpty(summary.SuggestedSubject) ? "无实质内容差异" : "建议标题：" + summary.SuggestedSubject);
            var subtitle = DialogLayout.Label(subtitleText);
            subtitle.ForeColor = SystemColors.GrayText;
            layout.Controls.Add(subtitle, 0, 1);

            var content = new TextBox
            {
                ReadOnly = true,
                Multiline = true,
                WordWrap = true,
                ScrollBars = ScrollBars.Vertical,
                TabStop = false,
                Dock = DockStyle.Fill,
                BackColor = SystemColors.Window,
                ForeColor = SystemColors.WindowText,
                Text = (summary == null || String.IsNullOrEmpty(summary.DiffText) ? "没有检测到改动。" : summary.DiffText)
                    .Replace("\r\n", "\n").Replace("\n", Environment.NewLine),
                AccessibleName = "变更摘要内容"
            };
            layout.Controls.Add(content, 0, 2);

            var actions = DialogLayout.Buttons(true);
            var close = DialogLayout.Button("关闭");
            close.DialogResult = DialogResult.Cancel;
            var copy = DialogLayout.Button("复制摘要");
            copy.Click += (sender, args) =>
            {
                try
                {
                    Clipboard.SetText(content.Text);
                    copy.Text = "已复制";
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
