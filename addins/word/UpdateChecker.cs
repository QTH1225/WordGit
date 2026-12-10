using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Xml;

namespace WordGit
{
    internal enum UpdateState { Available, Current, LocalNewer, NoRelease, RateLimited, Unavailable, Unsupported }

    internal sealed class UpdateDownloadProgress
    {
        internal long Received;
        internal long Total;
        internal int Percent;
        internal string Message;
    }

    internal sealed class DownloadedInstaller
    {
        internal string FilePath;
        internal bool VerifiedSha256;
        internal string Sha256;
    }

    internal sealed class UpdateResult
    {
        internal readonly UpdateState State;
        internal readonly string Message, Version, Notes, DownloadUrl;
        internal UpdateResult(UpdateState state, string message, string version = null, string notes = null, string downloadUrl = null)
        {
            State = state;
            Message = message;
            Version = version;
            Notes = notes;
            DownloadUrl = downloadUrl;
        }
    }

    internal sealed class ReleaseVersion : IComparable<ReleaseVersion>
    {
        private static readonly Regex Pattern = new Regex(@"\Av?(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})(?:\.(0|[1-9][0-9]{0,8})|-beta\.([1-9][0-9]{0,8}))?\z");
        private readonly Version number;
        private readonly int beta;
        internal readonly string Text;
        internal bool IsBeta { get { return beta != 0; } }

        private ReleaseVersion(Match match)
        {
            number = new Version(Int32.Parse(match.Groups[1].Value), Int32.Parse(match.Groups[2].Value),
                Int32.Parse(match.Groups[3].Value), match.Groups[4].Success ? Int32.Parse(match.Groups[4].Value) : 0);
            beta = match.Groups[5].Success ? Int32.Parse(match.Groups[5].Value) : 0;
            Text = match.Value.TrimStart('v');
        }

        internal static ReleaseVersion Parse(string text)
        {
            if (text == null) return null;
            var match = Pattern.Match(text);
            return match.Success ? new ReleaseVersion(match) : null;
        }

        public int CompareTo(ReleaseVersion other)
        {
            var order = number.CompareTo(other.number);
            if (order != 0 || beta == other.beta) return order;
            if (!IsBeta) return 1;
            if (!other.IsBeta) return -1;
            return beta.CompareTo(other.beta);
        }
    }

    internal static class UpdateChecker
    {
        internal static async Task<UpdateResult> CheckAsync(string current, bool beta, CancellationToken cancellation)
        {
            using (var handler = new HttpClientHandler { AllowAutoRedirect = false, SslProtocols = SslProtocols.Tls12 })
            using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 1024 * 1024 })
                return await CheckAsync(current, beta, client, cancellation).ConfigureAwait(false);
        }

        internal static async Task<UpdateResult> CheckAsync(string current, bool beta, HttpClient client, CancellationToken cancellation)
        {
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, AppInfo.ReleasesApi))
                {
                    request.Headers.UserAgent.ParseAdd("WordGit/" + AppInfo.DisplayVersion);
                    request.Headers.Accept.ParseAdd("application/vnd.github+json");
                    request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
                    using (var response = await client.SendAsync(request, cancellation).ConfigureAwait(false))
                    {
                        if (response.StatusCode == HttpStatusCode.NotFound) return NoRelease();
                        if (response.StatusCode == HttpStatusCode.Forbidden || (int)response.StatusCode == 429)
                            return await CheckPublicReleaseAsync(current, beta, client, cancellation).ConfigureAwait(false)
                                ?? new UpdateResult(UpdateState.RateLimited, UiText.UpdateRateLimited);
                        if (!response.IsSuccessStatusCode)
                            return new UpdateResult(UpdateState.Unavailable, UiText.Format(UiText.UpdateHttpFailed, (int)response.StatusCode));
                        return Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false), current, beta);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (cancellation.IsCancellationRequested) throw;
                return new UpdateResult(UpdateState.Unavailable, UiText.UpdateTimeout);
            }
            catch (HttpRequestException)
            {
                return new UpdateResult(UpdateState.Unavailable, UiText.UpdateNoConnection);
            }
        }

        // GitHub's latest-release redirect identifies the stable release. The Atom feed provides
        // release notes and explicitly named Beta tags without using the rate-limited JSON API.
        private static async Task<UpdateResult> CheckPublicReleaseAsync(string current, bool beta, HttpClient client, CancellationToken cancellation)
        {
            var installed = ReleaseVersion.Parse(current);
            if (installed == null) return new UpdateResult(UpdateState.Unsupported, UiText.UpdateBadVersion);
            string page;
            using (var response = await client.GetAsync(AppInfo.ReleasesUrl + "/latest", cancellation).ConfigureAwait(false))
            {
                var location = response.Headers.Location;
                page = (int)response.StatusCode >= 300 && (int)response.StatusCode < 400 && location != null
                    ? new Uri(new Uri(AppInfo.ReleasesUrl + "/"), location).AbsoluteUri : null;
            }
            var latest = VersionFromReleasePage(page);
            if (latest != null && latest.IsBeta && !beta) latest = null;
            if (latest == null) page = null;
            if (!beta && latest != null && latest.CompareTo(installed) <= 0) return VersionStatus(installed, latest);

            string notes = null;
            using (var response = await client.GetAsync(AppInfo.ReleasesUrl + ".atom", cancellation).ConfigureAwait(false))
            {
                if (response.IsSuccessStatusCode)
                {
                    try
                    {
                        var document = new XmlDocument { XmlResolver = null };
                        using (var text = new StringReader(await response.Content.ReadAsStringAsync().ConfigureAwait(false)))
                        using (var reader = XmlReader.Create(text, new XmlReaderSettings
                        {
                            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024
                        })) document.Load(reader);
                        var namespaces = new XmlNamespaceManager(document.NameTable);
                        namespaces.AddNamespace("atom", "http://www.w3.org/2005/Atom");
                        foreach (XmlNode entry in document.SelectNodes("/atom:feed/atom:entry", namespaces))
                        {
                            var link = entry.SelectSingleNode("atom:link/@href", namespaces);
                            var candidate = VersionFromReleasePage(link == null ? null : link.Value);
                            if (candidate == null) continue;
                            if (link.Value == page || (beta && candidate.IsBeta && (latest == null || candidate.CompareTo(latest) > 0)))
                            {
                                latest = candidate;
                                page = link.Value;
                                var content = entry.SelectSingleNode("atom:content", namespaces);
                                notes = content == null ? null : FormatFeedNotes(content.InnerText);
                            }
                        }
                    }
                    catch (XmlException) { }
                }
            }
            if (latest == null) return null;
            var status = VersionStatus(installed, latest);
            if (status != null) return status;

            var tag = page.Substring((AppInfo.ReleasesUrl + "/tag/").Length);
            var installer = AppInfo.ReleasesUrl + "/download/" + tag + "/WordGit-" + latest.Text + "-Setup.exe";
            using (var request = new HttpRequestMessage(HttpMethod.Head, installer))
            using (var response = await client.SendAsync(request, cancellation).ConfigureAwait(false))
            {
                var location = response.Headers.Location;
                if (response.Content != null && response.IsSuccessStatusCode && response.Content.Headers.ContentDisposition != null)
                    page = installer;
                else if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400 && location != null &&
                    location.IsAbsoluteUri && location.Scheme == Uri.UriSchemeHttps &&
                    (location.Host == "release-assets.githubusercontent.com" || location.Host == "objects.githubusercontent.com"))
                    page = installer;
            }
            return Available(installed, latest, notes ?? UiText.UpdateNotesUnavailable, page);
        }

        private static ReleaseVersion VersionFromReleasePage(string url)
        {
            var prefix = AppInfo.ReleasesUrl + "/tag/v";
            if (url == null || !url.StartsWith(prefix, StringComparison.Ordinal)) return null;
            var tag = url.Substring(prefix.Length);
            var version = ReleaseVersion.Parse(tag);
            return version != null && version.Text == tag ? version : null;
        }

        private static string FormatFeedNotes(string html)
        {
            var text = Regex.Replace(html, @"(?i)<li\b[^>]*>", "• ");
            text = Regex.Replace(text, @"(?i)(</(?:li|p|h[1-6])>|<br\s*/?>)[ \t]*(?:\r?\n)?", "\n");
            return WebUtility.HtmlDecode(Regex.Replace(text, @"<[^>]*>", "")).Trim();
        }

        internal static UpdateResult Parse(string json, string current, bool beta)
        {
            var installed = ReleaseVersion.Parse(current);
            if (installed == null) return new UpdateResult(UpdateState.Unsupported, UiText.UpdateBadVersion);
            try
            {
                var releases = new JavaScriptSerializer { MaxJsonLength = 1024 * 1024 }.DeserializeObject(json) as object[];
                if (releases == null) return InvalidResponse();
                ReleaseVersion latest = null;
                Dictionary<string, object> selected = null;
                foreach (var item in releases)
                {
                    var release = item as Dictionary<string, object>;
                    object draft, prerelease;
                    if (release == null || !release.TryGetValue("draft", out draft) || !(draft is bool) ||
                        !release.TryGetValue("prerelease", out prerelease) || !(prerelease is bool)) return InvalidResponse();
                    var version = ReleaseVersion.Parse(Field(release, "tag_name") as string);
                    if (version == null || (bool)draft ||
                        (version.IsBeta && !beta) || ((bool)prerelease && !version.IsBeta)) continue;
                    if (latest != null && version.CompareTo(latest) <= 0) continue;
                    latest = version;
                    selected = release;
                }
                if (latest == null) return NoRelease();
                var status = VersionStatus(installed, latest);
                if (status != null) return status;

                var name = "WordGit-" + latest.Text + "-Setup.exe";
                var tag = (string)Field(selected, "tag_name");
                var link = AppInfo.ReleasesUrl + "/tag/" + tag;
                var assets = Field(selected, "assets") as object[];
                if (assets != null && Array.Exists(assets, item =>
                {
                    var asset = item as Dictionary<string, object>;
                    return asset != null && (Field(asset, "name") as string) == name && (Field(asset, "state") as string) == "uploaded";
                })) link = AppInfo.ReleasesUrl + "/download/" + tag + "/" + name;
                return Available(installed, latest, Field(selected, "body") as string, link);
            }
            catch (ArgumentException) { return InvalidResponse(); }
            catch (InvalidOperationException) { return InvalidResponse(); }
        }

        private static UpdateResult VersionStatus(ReleaseVersion installed, ReleaseVersion latest)
        {
            var order = latest.CompareTo(installed);
            if (order < 0) return new UpdateResult(UpdateState.LocalNewer, UiText.Format(UiText.UpdateLocalNewer, latest.Text));
            if (order == 0) return new UpdateResult(UpdateState.Current, UiText.Format(UiText.UpdateCurrent, latest.Text));
            return null;
        }

        private static UpdateResult Available(ReleaseVersion installed, ReleaseVersion latest, string body, string link)
        {
            var notes = String.IsNullOrWhiteSpace(body) ? UiText.UpdateNoNotes : body.Trim();
            if (notes.Length > 24000) notes = notes.Substring(0, 24000) + "\n…";
            return new UpdateResult(UpdateState.Available, UiText.Format(UiText.UpdateVersions, installed.Text, latest.Text),
                latest.Text, notes, link);
        }

        internal static bool IsDirectInstallerUrl(string url)
        {
            return !String.IsNullOrEmpty(url) && AppInfo.IsAllowed(url) &&
                url.StartsWith(AppInfo.ReleasesUrl + "/download/", StringComparison.Ordinal) &&
                url.EndsWith("-Setup.exe", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsTrustedDownloadHost(Uri uri)
        {
            if (uri == null || !uri.IsAbsoluteUri || !String.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return false;
            var host = uri.Host ?? "";
            return String.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(host, "release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(host, "github-releases.githubusercontent.com", StringComparison.OrdinalIgnoreCase);
        }

        internal static string ParseExpectedSha256(string sumsContent, string fileName)
        {
            if (String.IsNullOrWhiteSpace(sumsContent) || String.IsNullOrWhiteSpace(fileName)) return null;
            foreach (var raw in sumsContent.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var line = raw.Trim();
                if (line.Length < 66) continue;
                var match = Regex.Match(line, @"\A([0-9a-fA-F]{64})\s+\*?(.+)\z");
                if (!match.Success) continue;
                var name = Path.GetFileName(match.Groups[2].Value.Trim());
                if (String.Equals(name, fileName, StringComparison.OrdinalIgnoreCase))
                    return match.Groups[1].Value.ToLowerInvariant();
            }
            return null;
        }

        internal static async Task<DownloadedInstaller> DownloadInstallerAsync(
            string downloadUrl, string version, IProgress<UpdateDownloadProgress> progress, CancellationToken cancellation)
        {
            using (var handler = new HttpClientHandler { AllowAutoRedirect = false, SslProtocols = SslProtocols.Tls12 })
            using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) })
                return await DownloadInstallerAsync(downloadUrl, version, progress, client, null, cancellation).ConfigureAwait(false);
        }

        private static string TryPrepareWritableFolder(string candidate)
        {
            if (String.IsNullOrWhiteSpace(candidate)) return null;
            string full = null;
            var existed = false;
            try
            {
                full = Path.GetFullPath(candidate.Trim().Trim('"'));
                existed = Directory.Exists(full);
                Directory.CreateDirectory(full);
                var probe = Path.Combine(full, ".probe-" + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return full;
            }
            catch (Exception)
            {
                if (!existed && !String.IsNullOrEmpty(full))
                {
                    try { if (Directory.Exists(full) && Directory.GetFileSystemEntries(full).Length == 0) Directory.Delete(full, false); }
                    catch (Exception) { }
                }
                return null;
            }
        }

        internal static string ResolveDownloadDirectory(string destinationDirectory)
        {
            if (!String.IsNullOrEmpty(destinationDirectory)) return destinationDirectory;
            var candidates = new List<string>();
            var envTemp = Environment.GetEnvironmentVariable("WORDGIT_TEMP");
            if (String.IsNullOrWhiteSpace(envTemp))
            {
                try { envTemp = Environment.GetEnvironmentVariable("WORDGIT_TEMP", EnvironmentVariableTarget.User); }
                catch (Exception) { }
            }
            if (!String.IsNullOrWhiteSpace(envTemp))
                candidates.Add(Path.Combine(envTemp.Trim().Trim('"'), "WordGit-Update"));
            try { candidates.Add(Path.Combine(Path.GetTempPath(), "WordGit-Update")); }
            catch (Exception) { }
            try { candidates.Add(Path.Combine(AppPaths.Root, "updates")); }
            catch (Exception) { }
            try
            {
                var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!String.IsNullOrEmpty(profile))
                    candidates.Add(Path.Combine(profile, "WordGit-Update"));
            }
            catch (Exception) { }
            foreach (var candidate in candidates)
            {
                var verified = TryPrepareWritableFolder(candidate);
                if (verified != null) return verified;
            }
            return Path.Combine(Path.GetTempPath(), "WordGit-Update");
        }

        internal static async Task<DownloadedInstaller> DownloadInstallerAsync(
            string downloadUrl, string version, IProgress<UpdateDownloadProgress> progress,
            HttpClient client, string destinationDirectory, CancellationToken cancellation)
        {
            if (!IsDirectInstallerUrl(downloadUrl))
                throw new InvalidOperationException(UiText.UpdateUntrustedLink);

            var fileName = Path.GetFileName(new Uri(downloadUrl).AbsolutePath);
            if (String.IsNullOrEmpty(fileName))
                throw new InvalidOperationException(UiText.UpdateBadFileName);

            var folder = ResolveDownloadDirectory(destinationDirectory);
            Directory.CreateDirectory(folder);
            var targetPath = Path.Combine(folder, fileName);
            var partPath = targetPath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".part";

            string expectedHash = null;
            var slash = downloadUrl.LastIndexOf('/');
            if (slash > 0)
            {
                var sumsUrl = downloadUrl.Substring(0, slash + 1) + "SHA256SUMS.txt";
                if (progress != null)
                    progress.Report(new UpdateDownloadProgress { Percent = -1, Message = UiText.UpdateReadingChecksums });
                try
                {
                    using (var sumsResp = await SendTrustedGetAsync(client, sumsUrl, cancellation).ConfigureAwait(false))
                    {
                        if (sumsResp != null && sumsResp.IsSuccessStatusCode)
                        {
                            var text = await sumsResp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            expectedHash = ParseExpectedSha256(text, fileName);
                        }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { expectedHash = null; }
            }

            if (progress != null)
                progress.Report(new UpdateDownloadProgress { Percent = 0, Message = UiText.UpdateConnecting });

            try
            {
                using (var response = await SendTrustedGetAsync(client, downloadUrl, cancellation).ConfigureAwait(false))
                {
                    if (response == null || !response.IsSuccessStatusCode)
                        throw new InvalidOperationException(UiText.Format(UiText.UpdateDownloadHttpFailed, response == null ? 0 : (int)response.StatusCode));

                    var total = response.Content.Headers.ContentLength ?? -1L;
                    long received = 0;
                    var buffer = new byte[65536];
                    var header = new byte[2];
                    var headerRead = 0;
                    var lastReport = Environment.TickCount - 500;
                    string actualHash;

                    using (var sha = SHA256.Create())
                    using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var output = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        while (true)
                        {
                            var read = await input.ReadAsync(buffer, 0, buffer.Length, cancellation).ConfigureAwait(false);
                            if (read <= 0) break;
                            if (headerRead < 2)
                            {
                                var take = Math.Min(2 - headerRead, read);
                                Buffer.BlockCopy(buffer, 0, header, headerRead, take);
                                headerRead += take;
                            }
                            sha.TransformBlock(buffer, 0, read, null, 0);
                            await output.WriteAsync(buffer, 0, read, cancellation).ConfigureAwait(false);
                            received += read;

                            var now = Environment.TickCount;
                            if (progress != null && (unchecked(now - lastReport) >= 120 || (total > 0 && received >= total)))
                            {
                                lastReport = now;
                                var pct = total > 0 ? (int)Math.Min(100, Math.Max(0, received * 100L / total)) : -1;
                                var detail = total > 0
                                    ? UiText.Format(UiText.UpdateDownloadingPercent, version ?? "", pct, FormatSize(received), FormatSize(total))
                                    : UiText.Format(UiText.UpdateDownloadingBytes, version ?? "", FormatSize(received));
                                progress.Report(new UpdateDownloadProgress { Received = received, Total = total, Percent = pct, Message = detail });
                            }
                        }
                        sha.TransformFinalBlock(new byte[0], 0, 0);
                        actualHash = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                    }

                    if (received < 64 || headerRead < 2 || header[0] != 0x4D || header[1] != 0x5A)
                        throw new InvalidOperationException(UiText.UpdateNotInstaller);

                    if (!String.IsNullOrEmpty(expectedHash) && !String.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(UiText.UpdateChecksumFailed);

                    if (File.Exists(targetPath))
                    {
                        try { File.Delete(targetPath); }
                        catch (IOException) { targetPath = Path.Combine(folder, Path.GetFileNameWithoutExtension(fileName) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".exe"); }
                    }
                    File.Move(partPath, targetPath);

                    return new DownloadedInstaller
                    {
                        FilePath = targetPath,
                        VerifiedSha256 = !String.IsNullOrEmpty(expectedHash),
                        Sha256 = actualHash
                    };
                }
            }
            catch
            {
                try { if (File.Exists(partPath)) File.Delete(partPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        private static async Task<HttpResponseMessage> SendTrustedGetAsync(HttpClient client, string url, CancellationToken cancellation)
        {
            var current = new Uri(url);
            for (var hop = 0; hop < 4; hop++)
            {
                if (!IsTrustedDownloadHost(current))
                    throw new InvalidOperationException(UiText.Format(UiText.UpdateUntrustedRedirect, current.Host));
                var request = new HttpRequestMessage(HttpMethod.Get, current);
                request.Headers.UserAgent.ParseAdd("WordGit/" + AppInfo.DisplayVersion);
                var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
                var code = (int)response.StatusCode;
                if (code >= 300 && code < 400 && response.Headers.Location != null)
                {
                    var next = response.Headers.Location.IsAbsoluteUri
                        ? response.Headers.Location
                        : new Uri(current, response.Headers.Location);
                    response.Dispose();
                    request.Dispose();
                    current = next;
                    continue;
                }
                request.Dispose();
                return response;
            }
            throw new InvalidOperationException(UiText.UpdateTooManyRedirects);
        }

        private static string FormatSize(long bytes)
        {
            if (bytes >= 1024L * 1024L) return String.Format("{0:0.0} MB", bytes / (1024.0 * 1024.0));
            return String.Format("{0} KB", Math.Max(1L, bytes / 1024L));
        }

        private static object Field(Dictionary<string, object> entry, string name)
        {
            object value;
            return entry.TryGetValue(name, out value) ? value : null;
        }

        private static UpdateResult NoRelease()
        {
            return new UpdateResult(UpdateState.NoRelease, UiText.UpdateNoRelease);
        }

        private static UpdateResult InvalidResponse()
        {
            return new UpdateResult(UpdateState.Unavailable, UiText.UpdateBadData);
        }
    }
}
