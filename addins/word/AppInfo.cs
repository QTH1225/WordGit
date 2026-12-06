using System;
using System.Diagnostics;
using System.Windows.Forms;

namespace WordGit
{
    internal static class AppInfo
    {
        internal const string Author = "QTH1225";
        internal const string ProjectUrl = "https://github.com/QTH1225/WordGit";
        internal const string AuthorUrl = "https://github.com/QTH1225";
        internal const string ReleasesUrl = ProjectUrl + "/releases";
        internal const string IssuesUrl = ProjectUrl + "/issues";
        internal const string LicenseUrl = ProjectUrl + "/blob/main/LICENSE";
        internal const string DocsUrlZh = "https://qth1225.github.io/WordGit/";
        internal const string DocsUrlEn = "https://qth1225.github.io/WordGit/en/";
        internal static string DocsUrl { get { return String.Equals(UiLanguage.Code, "en", StringComparison.OrdinalIgnoreCase) ? DocsUrlEn : DocsUrlZh; } }
        internal const string ReleasesApi = "https://api.github.com/repos/QTH1225/WordGit/releases?per_page=25";
        internal static Version Version { get { return typeof(AppInfo).Assembly.GetName().Version; } }
        internal static string DisplayVersion { get { return ((System.Reflection.AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(typeof(AppInfo).Assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute))).InformationalVersion; } }

        internal static bool IsAllowed(string url)
        {
            return url == ProjectUrl || url == AuthorUrl || url == ReleasesUrl || url == IssuesUrl || url == LicenseUrl ||
                url == DocsUrlZh || url == DocsUrlEn || IsReleaseDownload(url);
        }

        private static bool IsReleaseDownload(string url)
        {
            if (String.IsNullOrEmpty(url) || !url.StartsWith(ReleasesUrl + "/", StringComparison.Ordinal)) return false;
            var parts = url.Substring(ReleasesUrl.Length + 1).Split('/');
            var version = parts.Length > 1 ? ReleaseVersion.Parse(parts[1]) : null;
            if (version == null) return false;
            return (parts.Length == 2 && parts[0] == "tag") ||
                (parts.Length == 3 && parts[0] == "download" && parts[2] == "WordGit-" + version.Text + "-Setup.exe");
        }
        internal static void OpenLink(IWin32Window owner, string url)
        {
            if (!IsAllowed(url))
            {
                ThemedMessageBox.Show(owner, UiText.AboutInvalidLink, "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception) { ThemedMessageBox.Show(owner, UiText.AboutBrowserFailed + Environment.NewLine + url,
                "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Information); }
        }
    }
}
