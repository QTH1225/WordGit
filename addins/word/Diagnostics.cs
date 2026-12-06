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
        internal static string KernelUnreachableHint { get { return UiText.ErrorKernelUnreachableHint; } }

        // Asks the kernel to classify a client-side message; replaceable by tests.
        internal static Func<string, ErrorHint> HintSource = ServiceClient.TryHint;

        internal static string FormatUserError(Exception error)
        {
            if (error == null) return UiText.ErrorUnknownOccurred;
            var message = String.IsNullOrWhiteSpace(error.Message) ? error.GetType().Name : error.Message.Trim();
            var hint = Hint(error, message);
            return String.IsNullOrEmpty(hint) ? message : message + Environment.NewLine + Environment.NewLine + UiText.Format(UiText.ErrorHint, hint);
        }

        private static string Hint(Exception error, string message)
        {
            for (var current = error; current != null; current = current.InnerException)
            {
                var service = current as ServiceException;
                if (service != null && service.Code != null) return service.Hint;
            }
            if (IsKernelUnreachable(error)) return KernelUnreachableHint;
            var hint = HintSource == null ? null : HintSource(ClientErrorText(error, message));
            return hint == null ? null : hint.Hint;
        }

        // ServiceClient marks the errors it raises when the kernel cannot be reached (no connection,
        // not running, timed out), so the hint does not depend on the message's language.
        private const string KernelUnreachableMark = "WordGit.KernelUnreachable";

        internal static T MarkKernelUnreachable<T>(T error) where T : Exception
        {
            error.Data[KernelUnreachableMark] = true;
            return error;
        }

        internal static bool IsKernelUnreachable(Exception error)
        {
            for (var current = error; current != null; current = current.InnerException)
                if (current.Data.Contains(KernelUnreachableMark)) return true;
            return false;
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
            report.AppendLine(UiText.DiagnosticsReportTitle);
            report.AppendLine(UiText.Format(UiText.DiagnosticsReportTime, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz")));
            report.AppendLine(UiText.Format(UiText.DiagnosticsReportVersion, AppInfo.DisplayVersion, AppInfo.Version));
            report.AppendLine(UiText.Format(UiText.DiagnosticsReportSystem, Environment.OSVersion + (Environment.Is64BitOperatingSystem ? " (x64)" : " (x86)")));
            report.AppendLine(UiText.Format(UiText.DiagnosticsReportProcess, Environment.Is64BitProcess ? "64-bit" : "32-bit"));
            report.AppendLine(UiText.Format(UiText.DiagnosticsReportRuntime, Environment.Version));
            if (!String.IsNullOrWhiteSpace(hostLabel))
                report.AppendLine(UiText.Format(UiText.DiagnosticsReportHost, hostLabel));
            report.AppendLine(UiText.Format(UiText.DiagnosticsReportTheme, PaneTheme.Current().IsDark ? UiText.DiagnosticsThemeDark : UiText.DiagnosticsThemeLight));

            if (serviceInfo != null)
            {
                report.AppendLine(UiText.Format(UiText.DiagnosticsReportKernel, serviceInfo.Version, serviceInfo.Os, serviceInfo.Arch));
                report.AppendLine(UiText.Format(UiText.DiagnosticsReportDataDirectory, ScrubSecrets(serviceInfo.DataDirectory ?? serviceInfo.Home)));
                var git = serviceInfo.Git;
                if (git == null) report.AppendLine(UiText.DiagnosticsReportGitUnknown);
                else
                {
                    report.AppendLine(UiText.Format(UiText.DiagnosticsReportGit, git.Describe));
                    if (git.Found) report.AppendLine(UiText.Format(UiText.DiagnosticsReportGitPath, ScrubSecrets(git.Path)));
                    else if (!String.IsNullOrWhiteSpace(git.Error)) report.AppendLine(UiText.Format(UiText.DiagnosticsReportGitError, ScrubSecrets(git.Error)));
                    if (git.Downloadable)
                        report.AppendLine(UiText.Format(UiText.DiagnosticsReportMinGit, git.PinnedVersion,
                            git.PinnedInstalled ? UiText.DiagnosticsMinGitDownloaded : UiText.DiagnosticsMinGitMissing));
                }
            }
            else if (!String.IsNullOrWhiteSpace(serviceError))
            {
                report.AppendLine(UiText.Format(UiText.DiagnosticsReportKernelError, ScrubSecrets(serviceError)));
            }
            else
            {
                report.AppendLine(UiText.DiagnosticsReportKernelUnknown);
            }

            var ai = AiCommitSettings.Load();
            report.AppendLine(ai.IsConfigured
                ? UiText.Format(UiText.DiagnosticsReportAiConfigured, ai.Model, ai.IsLocalEndpoint ? UiText.DialogYes : UiText.DialogNo)
                : UiText.DiagnosticsReportAiOff);
            report.AppendLine(UiText.Format(UiText.DiagnosticsReportLogFile, ScrubSecrets(AppPaths.LogFile)));

            var tail = ReadLogTail(AppPaths.LogFile, 30);
            report.AppendLine();
            report.AppendLine(UiText.DiagnosticsReportLogTail);
            report.AppendLine(String.IsNullOrEmpty(tail) ? UiText.DiagnosticsReportNoLog : tail);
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
            catch (IOException) { return UiText.DiagnosticsLogReadFailed; }
            catch (UnauthorizedAccessException) { return UiText.DiagnosticsLogDenied; }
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
                ThemedMessageBox.Show(owner, UiText.DiagnosticsOpenLogsFailed + Environment.NewLine + folder + Environment.NewLine + error.Message,
                    "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
