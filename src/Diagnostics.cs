using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace WordGit
{
    // Shareable diagnostics and actionable troubleshooting hints for common Word/Windows failures.
    internal static class Diagnostics
    {
        private static readonly Regex BearerPattern = new Regex(@"(?i)(Bearer\s+)([A-Za-z0-9._\-+/=]{8,})", RegexOptions.Compiled);
        private static readonly Regex TokenHeaderPattern = new Regex(@"(?i)(x-wordgit-token\s*[:=]\s*)([^\s,;""']+)", RegexOptions.Compiled);
        private static readonly Regex SecretKeyPattern = new Regex(@"\b(sk-[A-Za-z0-9_\-]{12,}|gh[pou]_[A-Za-z0-9]{12,}|glpat-[A-Za-z0-9_\-]{12,})\b", RegexOptions.Compiled);
        private static readonly Regex UrlCredentialPattern = new Regex(@"(https?://)([^/\s:@]+):([^/\s@]+)@", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        internal static string ScrubSecrets(string text)
        {
            if (String.IsNullOrEmpty(text)) return text ?? "";
            var scrubbed = AppPaths.Redact(text);
            scrubbed = BearerPattern.Replace(scrubbed, "$1[REDACTED]");
            scrubbed = TokenHeaderPattern.Replace(scrubbed, "$1[REDACTED]");
            scrubbed = SecretKeyPattern.Replace(scrubbed, "[REDACTED]");
            scrubbed = UrlCredentialPattern.Replace(scrubbed, "$1[REDACTED]:[REDACTED]@");
            return scrubbed;
        }

        // The kernel classifies every error (crates/wordgit/src/hints.rs): its own errors arrive as a
        // ServiceException with code and hint, errors raised here are sent to ui/hint. The only rule
        // kept here is "the kernel is unreachable", which the kernel cannot answer.
        internal const string KernelUnreachableHint = "请关闭并重新打开 Word；若仍无法连接，请在「关于 WordGit」中复制诊断信息以排查原因。";

        // Asks the kernel to classify a client-side message; replaceable by tests.
        internal static Func<string, ErrorHint> HintSource = ServiceClient.TryHint;

        internal static string FormatUserError(Exception error)
        {
            if (error == null) return "发生未知错误。";
            var message = String.IsNullOrWhiteSpace(error.Message) ? error.GetType().Name : error.Message.Trim();
            var hint = Hint(error, message);
            return String.IsNullOrEmpty(hint) ? message : message + Environment.NewLine + Environment.NewLine + "排查建议：" + hint;
        }

        private static string Hint(Exception error, string message)
        {
            for (var current = error; current != null; current = current.InnerException)
            {
                var service = current as ServiceException;
                if (service != null && service.Code != null) return service.Hint;
            }
            var text = message + (error.InnerException == null ? "" : " " + error.InnerException.Message);
            if (IsKernelUnreachable(text)) return KernelUnreachableHint;
            var hint = HintSource == null ? null : HintSource(ClientErrorText(error, message));
            return hint == null ? null : hint.Hint;
        }

        internal static bool IsKernelUnreachable(string text)
        {
            return ContainsAny(text, "无法连接 WordGit 内核", "内核没有运行", "内核响应超时");
        }

        // What ui/hint classifies: type and message of the error and its causes. A Windows sharing or
        // lock violation is named explicitly, since its localized text varies.
        private static string ClientErrorText(Exception error, string message)
        {
            var text = new StringBuilder(error.GetType().FullName + ": " + message);
            for (var inner = error.InnerException; inner != null; inner = inner.InnerException)
                text.Append(" | " + inner.GetType().FullName + ": " + inner.Message);
            var hresult = error is IOException || error is COMException ? Marshal.GetHRForException(error) : 0;
            if (hresult == unchecked((int)0x80070020) || hresult == unchecked((int)0x80070021)) text.Append(" (sharing violation)");
            return text.ToString();
        }

        internal static string BuildReport(ServiceInfo serviceInfo = null, string serviceError = null, string hostLabel = null)
        {
            var report = new StringBuilder();
            report.AppendLine("=== WordGit 诊断信息 ===");
            report.AppendLine("时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));
            report.AppendLine("插件版本：" + AppInfo.DisplayVersion + " (" + AppInfo.Version + ")");
            report.AppendLine("系统：" + Environment.OSVersion + (Environment.Is64BitOperatingSystem ? " (x64)" : " (x86)"));
            report.AppendLine("进程位数：" + (Environment.Is64BitProcess ? "64-bit" : "32-bit"));
            report.AppendLine(".NET 运行时：" + Environment.Version);
            if (!String.IsNullOrWhiteSpace(hostLabel))
                report.AppendLine("宿主：" + hostLabel);
            report.AppendLine("主题模式：" + (PaneTheme.Current().IsDark ? "深色" : "浅色"));

            if (serviceInfo != null)
            {
                report.AppendLine("本地内核：已连接 v" + serviceInfo.Version + " (" + serviceInfo.Os + "/" + serviceInfo.Arch + ")");
                report.AppendLine("数据目录：" + ScrubSecrets(serviceInfo.DataDirectory ?? serviceInfo.Home));
                var git = serviceInfo.Git;
                if (git == null) report.AppendLine("Git：内核未报告（旧版内核）");
                else
                {
                    report.AppendLine("Git：" + git.Describe);
                    if (git.Found) report.AppendLine("Git 路径：" + ScrubSecrets(git.Path));
                    else if (!String.IsNullOrWhiteSpace(git.Error)) report.AppendLine("Git 查找结果：" + ScrubSecrets(git.Error));
                    if (git.Downloadable)
                        report.AppendLine("MinGit " + git.PinnedVersion + "：" + (git.PinnedInstalled ? "已下载" : "未下载"));
                }
            }
            else if (!String.IsNullOrWhiteSpace(serviceError))
            {
                report.AppendLine("本地内核：未连接（" + ScrubSecrets(serviceError) + "）");
            }
            else
            {
                report.AppendLine("本地内核：未探测");
            }

            var ai = AiCommitSettings.Load();
            report.AppendLine("AI 摘要：" + (ai.IsConfigured ? "已配置（模型：" + ai.Model + "，本地接口：" + (ai.IsLocalEndpoint ? "是" : "否") + "）" : "未配置（使用本地规则摘要）"));
            report.AppendLine("日志文件：" + ScrubSecrets(AppPaths.LogFile));

            var tail = ReadLogTail(AppPaths.LogFile, 30);
            report.AppendLine();
            report.AppendLine("--- 最近日志（已脱敏） ---");
            report.AppendLine(String.IsNullOrEmpty(tail) ? "（暂无错误日志）" : tail);
            return report.ToString().TrimEnd();
        }

        internal static string ReadLogTail(string logFile, int maxLines)
        {
            try
            {
                if (String.IsNullOrEmpty(logFile) || !File.Exists(logFile)) return "";
                var lines = new Queue<string>();
                using (var stream = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (lines.Count >= maxLines) lines.Dequeue();
                        lines.Enqueue(ScrubSecrets(line));
                    }
                }
                return String.Join(Environment.NewLine, lines.ToArray());
            }
            catch (IOException) { return "（日志读取失败）"; }
            catch (UnauthorizedAccessException) { return "（无权限读取日志）"; }
        }

        // The running kernel reports where it logs (info.logDirectory); the add-in's own log sits in
        // the same folder, which is used when the kernel is not running.
        internal static string LogDirectory()
        {
            string serviceError;
            var info = ServiceClient.TryReadRunningInfo(out serviceError);
            return info != null && !String.IsNullOrEmpty(info.LogDirectory) ? info.LogDirectory : Path.GetDirectoryName(AppPaths.LogFile);
        }

        internal static void OpenLogDirectory(IWin32Window owner)
        {
            var folder = LogDirectory();
            try
            {
                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
            }
            catch (Exception error)
            {
                ThemedMessageBox.Show(owner, "无法打开日志目录：" + Environment.NewLine + folder + Environment.NewLine + error.Message,
                    "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static bool ContainsAny(string text, params string[] needles)
        {
            if (String.IsNullOrEmpty(text)) return false;
            foreach (var needle in needles)
                if (text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }
    }
}
