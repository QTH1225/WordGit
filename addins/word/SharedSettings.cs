// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace WordGit
{
    // settings/get of the kernel (crates/wordgit/src/settings.rs): one configuration for Word and
    // WPS. The API key itself is not part of it; HasApiKey tells whether one is stored.
    internal sealed class AppSettings
    {
        internal const int MinSplit = 15;
        internal const int MaxSplit = 85;
        internal const int DefaultWorkspaceSplit = 66;
        internal const int DefaultHistorySplit = 42;

        internal string Language = "auto", EffectiveLanguage = "zh-CN", Theme = "auto";
        internal string[] Languages = new string[0];
        internal string AuthorName = "", AuthorEmail = "";
        internal string AiBaseUrl = "", AiModel = "", AiStyle = "detailed", AiLanguage = "auto", AiExtraPrompt = "";
        internal bool HasApiKey, BetaUpdates, AutoCheckUpdates = true, ReminderEnabled = true;
        internal bool AutoOpenWorkspace, AutoOpenHistory, HideSingleTopTab;
        internal string WorkspaceDock = "left", HistoryDock = "right", TabsPosition = "sidebar";
        internal string WorkspaceOrder = "files-first", HistoryOrder = "review-first";
        internal int WorkspaceSplit = DefaultWorkspaceSplit, HistorySplit = DefaultHistorySplit;
        internal int MinPaneSplit = MinSplit, MaxPaneSplit = MaxSplit;
        internal int RecentClosedLimit = 10, MinRecentClosedLimit = 0, MaxRecentClosedLimit = 50;
        internal int ReminderMinutes = 60, MinReminderMinutes = 5, MaxReminderMinutes = 1440;
        // "dpapi" on Windows: the kernel encrypts the key for the current Windows user.
        internal string SecretProtection = "dpapi";

        internal static string NormalizeDock(string value, string fallback)
        {
            if (String.Equals(value, "left", StringComparison.OrdinalIgnoreCase)) return "left";
            if (String.Equals(value, "right", StringComparison.OrdinalIgnoreCase)) return "right";
            return fallback;
        }

        internal static string NormalizeTabsPosition(string value)
        {
            return String.Equals(value, "top", StringComparison.OrdinalIgnoreCase) ? "top" : "sidebar";
        }

        internal static string NormalizeWorkspaceOrder(string value)
        {
            return String.Equals(value, "tabs-first", StringComparison.OrdinalIgnoreCase) ? "tabs-first" : "files-first";
        }

        internal static string NormalizeHistoryOrder(string value)
        {
            return String.Equals(value, "commits-first", StringComparison.OrdinalIgnoreCase) ? "commits-first" : "review-first";
        }

        internal static int ClampPaneSplit(int value, int fallback)
        {
            if (value <= 0) return fallback;
            return Math.Max(MinSplit, Math.Min(MaxSplit, value));
        }

        internal static AppSettings From(Dictionary<string, object> value)
        {
            if (value == null) return new AppSettings();
            var author = Json.Object(value, "author");
            var ai = Json.Object(value, "ai");
            var updates = Json.Object(value, "updates");
            var reminder = Json.Object(value, "reminder");
            var panes = Json.Object(value, "panes");
            var autoCheck = updates == null || !updates.ContainsKey("autoCheck") || Json.Bool(updates, "autoCheck");
            var minRecent = panes != null && panes.ContainsKey("minRecentClosedLimit") ? Math.Max(0, Json.Int(panes, "minRecentClosedLimit")) : 0;
            var maxRecent = panes != null && panes.ContainsKey("maxRecentClosedLimit") ? Math.Max(minRecent, Json.Int(panes, "maxRecentClosedLimit")) : 50;
            var recentLimit = panes != null && panes.ContainsKey("recentClosedLimit")
                ? Math.Max(minRecent, Math.Min(maxRecent, Json.Int(panes, "recentClosedLimit")))
                : 10;
            var minSplit = panes != null && panes.ContainsKey("minPaneSplit") ? Math.Max(5, Json.Int(panes, "minPaneSplit")) : MinSplit;
            var maxSplit = panes != null && panes.ContainsKey("maxPaneSplit") ? Math.Max(minSplit, Json.Int(panes, "maxPaneSplit")) : MaxSplit;
            var wsSplit = panes != null && panes.ContainsKey("workspaceSplit")
                ? Math.Max(minSplit, Math.Min(maxSplit, Json.Int(panes, "workspaceSplit")))
                : DefaultWorkspaceSplit;
            var histSplit = panes != null && panes.ContainsKey("historySplit")
                ? Math.Max(minSplit, Math.Min(maxSplit, Json.Int(panes, "historySplit")))
                : DefaultHistorySplit;
            return new AppSettings
            {
                Language = Json.String(value, "language") ?? "auto",
                Theme = Json.String(value, "theme") ?? "auto",
                EffectiveLanguage = Json.String(value, "effectiveLanguage") ?? UiLanguage.Code,
                Languages = Json.Strings(value, "languages"),
                AuthorName = Json.String(author, "name") ?? "",
                AuthorEmail = Json.String(author, "email") ?? "",
                AiBaseUrl = Json.String(ai, "baseUrl") ?? "",
                AiModel = Json.String(ai, "model") ?? "",
                AiStyle = Json.String(ai, "style") ?? "detailed",
                AiLanguage = Json.String(ai, "language") ?? "auto",
                AiExtraPrompt = Json.String(ai, "extraPrompt") ?? "",
                HasApiKey = Json.Bool(ai, "hasApiKey"),
                BetaUpdates = Json.Bool(updates, "beta"),
                AutoCheckUpdates = autoCheck,
                ReminderEnabled = Json.Bool(reminder, "enabled"),
                AutoOpenWorkspace = Json.Bool(panes, "autoOpenWorkspace"),
                AutoOpenHistory = Json.Bool(panes, "autoOpenHistory"),
                HideSingleTopTab = Json.Bool(panes, "hideSingleTopTab"),
                WorkspaceDock = NormalizeDock(Json.String(panes, "workspaceDock"), "left"),
                HistoryDock = NormalizeDock(Json.String(panes, "historyDock"), "right"),
                TabsPosition = NormalizeTabsPosition(Json.String(panes, "tabsPosition")),
                WorkspaceOrder = NormalizeWorkspaceOrder(Json.String(panes, "workspaceOrder")),
                WorkspaceSplit = wsSplit,
                HistoryOrder = NormalizeHistoryOrder(Json.String(panes, "historyOrder")),
                HistorySplit = histSplit,
                MinPaneSplit = minSplit,
                MaxPaneSplit = maxSplit,
                RecentClosedLimit = recentLimit,
                MinRecentClosedLimit = minRecent,
                MaxRecentClosedLimit = maxRecent,
                ReminderMinutes = Json.Int(reminder, "minutes"),
                MinReminderMinutes = Math.Max(1, Json.Int(reminder, "minMinutes")),
                MaxReminderMinutes = Math.Max(1, Json.Int(reminder, "maxMinutes")),
                SecretProtection = Json.String(value, "secretProtection") ?? "dpapi",
            };
        }
    }

    internal sealed class DocumentHistoryInfo
    {
        internal bool CanDelete;
        internal string State = "", Document = "", FileName = "", ProjectName = "", SizeText = "", Summary = "";
        internal int Commits, Branches;
        internal long Bytes;

        internal static DocumentHistoryInfo From(Dictionary<string, object> value)
        {
            if (value == null) return new DocumentHistoryInfo();
            return new DocumentHistoryInfo
            {
                CanDelete = Json.Bool(value, "canDelete"),
                State = Json.String(value, "state") ?? "",
                Document = Json.String(value, "document") ?? "",
                FileName = Json.String(value, "fileName") ?? "",
                ProjectName = Json.String(value, "projectName") ?? "",
                Commits = Json.Int(value, "commits"),
                Branches = Json.Int(value, "branches"),
                Bytes = StorageStats.ReadLongValue(value, "bytes"),
                SizeText = Json.String(value, "sizeText") ?? "",
                Summary = Json.String(value, "summary") ?? "",
            };
        }
    }

    internal sealed class StorageStats
    {
        internal string DataDirectory = "", Summary = "";
        internal long RepositoriesBytes, SessionsBytes, LogsBytes, TotalBytes;
        internal int RepositoriesCount, SessionsCount, LogsCount;
        internal DocumentHistoryInfo DocumentHistory = new DocumentHistoryInfo();

        internal static StorageStats From(Dictionary<string, object> value)
        {
            if (value == null) return new StorageStats();
            return new StorageStats
            {
                DataDirectory = Json.String(value, "dataDirectory") ?? "",
                Summary = Json.String(value, "summary") ?? "",
                RepositoriesBytes = ReadLongValue(value, "repositoriesBytes"),
                RepositoriesCount = Json.Int(value, "repositoriesCount"),
                SessionsBytes = ReadLongValue(value, "sessionsBytes"),
                SessionsCount = Json.Int(value, "sessionsCount"),
                LogsBytes = ReadLongValue(value, "logsBytes"),
                LogsCount = Json.Int(value, "logsCount"),
                TotalBytes = ReadLongValue(value, "totalBytes"),
                DocumentHistory = DocumentHistoryInfo.From(Json.Object(value, "documentHistory")),
            };
        }

        internal static long ReadLongValue(Dictionary<string, object> value, string key)
        {
            object item;
            if (value == null || !value.TryGetValue(key, out item) || item == null) return 0;
            if (item is long) return (long)item;
            if (item is int) return (int)item;
            long parsed;
            return Int64.TryParse(Convert.ToString(item, System.Globalization.CultureInfo.InvariantCulture), out parsed) ? parsed : 0;
        }
    }

    internal sealed class DeleteHistoryResult
    {
        internal bool Deleted;
        internal string Document = "", FileName = "", Message = "";
        internal long FreedBytes;
        internal StorageStats Stats;

        internal static DeleteHistoryResult From(Dictionary<string, object> value)
        {
            if (value == null) return new DeleteHistoryResult();
            return new DeleteHistoryResult
            {
                Deleted = Json.Bool(value, "deleted"),
                Document = Json.String(value, "document") ?? "",
                FileName = Json.String(value, "fileName") ?? "",
                FreedBytes = StorageStats.ReadLongValue(value, "freedBytes"),
                Message = Json.String(value, "message") ?? "",
                Stats = StorageStats.From(Json.Object(value, "stats")),
            };
        }
    }

    internal sealed class CacheCleanResult
    {
        internal int RemovedCount;
        internal string Message = "";
        internal StorageStats Stats;

        internal static CacheCleanResult From(Dictionary<string, object> value)
        {
            if (value == null) return new CacheCleanResult();
            return new CacheCleanResult
            {
                RemovedCount = Json.Int(value, "removedCount"),
                Message = Json.String(value, "message") ?? "",
                Stats = StorageStats.From(Json.Object(value, "stats")),
            };
        }
    }

    // project/commit: what was committed, unchanged or refused, with the kernel's summary.
    internal sealed class ProjectCommitResult
    {
        internal string Message;
        internal int Committed, Unchanged, Failed;
        internal ProjectOverview Project;

        internal static ProjectCommitResult From(Dictionary<string, object> value)
        {
            var project = Json.Object(value, "project");
            return new ProjectCommitResult
            {
                Message = Json.String(value, "message") ?? "",
                Committed = Json.Array(value, "committed").Length,
                Unchanged = Json.Array(value, "unchanged").Length,
                Failed = Json.Array(value, "failed").Length,
                Project = project == null ? null : ProjectOverview.From(project),
            };
        }
    }

    // The add-in's view of the shared settings: cached after the first read, refreshed on save.
    // Reading also moves settings older versions kept in the registry (AI service with its
    // DPAPI-protected key, beta updates) into the kernel once.
    internal static class SharedSettings
    {
        private static readonly object Gate = new object();
        private static AppSettings cached;
        private static bool migrated;

        // Replaceable by tests.
        internal static Func<ServiceClient> Client = ServiceClient.Connect;
        internal static Action<Dictionary<string, object>> PersistPaneLayoutOverride = null;

        // The cached settings, read from the kernel the first time; null when it cannot be reached.
        internal static AppSettings Current
        {
            get
            {
                lock (Gate) if (cached != null) return cached;
                return Reload();
            }
        }

        internal static void InvalidateCache()
        {
            lock (Gate) cached = null;
        }

        internal static AppSettings Reload()
        {
            try { return Load(); }
            catch (Exception error)
            {
                AppPaths.LogError("load settings: " + error.Message);
                lock (Gate) return cached;
            }
        }

        // Reads the settings from the kernel (starting it when needed); throws when it cannot.
        internal static AppSettings Load()
        {
            var client = Client();
            if (!migrated)
            {
                migrated = true;
                try { MigrateLegacy(client); }
                catch (Exception error) { AppPaths.LogError("migrate legacy settings: " + error.Message); }
            }
            return Remember(client.GetSettings());
        }

        // Sends the changed sections (see ServiceClient.SaveSettings); throws with the kernel's message.
        internal static AppSettings Save(Dictionary<string, object> patch)
        {
            return Remember(Client().SaveSettings(patch));
        }

        // Reads the saved theme preference directly from settings.json on startup before the kernel connects.
        internal static void LoadThemeFromDisk()
        {
            try
            {
                var value = ReadSettingsJson(System.IO.Path.Combine(ServiceClient.Root, "settings.json"));
                var theme = Json.String(value, "theme");
                if (!String.IsNullOrEmpty(theme)) PaneTheme.Preference = theme;
            }
            catch (Exception) { }
        }

        // Reads startup auto-open pane preferences from cached settings or directly from settings.json.
        internal static void ReadStartupPanes(out bool workspace, out bool history)
        {
            AppSettings snapshot;
            lock (Gate) snapshot = cached;
            if (snapshot != null)
            {
                workspace = snapshot.AutoOpenWorkspace;
                history = snapshot.AutoOpenHistory;
                return;
            }
            ReadStartupPanesFromFile(System.IO.Path.Combine(ServiceClient.Root, "settings.json"), out workspace, out history);
        }

        internal static void ReadStartupPanesFromFile(string file, out bool workspace, out bool history)
        {
            workspace = false;
            history = false;
            try
            {
                var value = ReadSettingsJson(file);
                var panes = Json.Object(value, "panes");
                if (panes == null) return;
                workspace = Json.Bool(panes, "autoOpenWorkspace");
                history = Json.Bool(panes, "autoOpenHistory");
            }
            catch (Exception) { }
        }

        // Reads the display limit for recently closed documents in the Project Panel.
        internal static int ReadRecentClosedLimit()
        {
            AppSettings snapshot;
            lock (Gate) snapshot = cached;
            if (snapshot != null)
                return Math.Max(0, Math.Min(WorkspacePreferences.MaxHistory, snapshot.RecentClosedLimit));
            return ReadRecentClosedLimitFromFile(System.IO.Path.Combine(ServiceClient.Root, "settings.json"));
        }

        internal static int ReadRecentClosedLimitFromFile(string file)
        {
            const int DefaultLimit = 10;
            try
            {
                var value = ReadSettingsJson(file);
                var panes = Json.Object(value, "panes");
                if (panes == null || !panes.ContainsKey("recentClosedLimit")) return DefaultLimit;
                return Math.Max(0, Math.Min(WorkspacePreferences.MaxHistory, Json.Int(panes, "recentClosedLimit")));
            }
            catch (Exception) { return DefaultLimit; }
        }

        internal static string ReadWorkspaceDock()
        {
            AppSettings snapshot;
            lock (Gate) snapshot = cached;
            if (snapshot != null) return AppSettings.NormalizeDock(snapshot.WorkspaceDock, "left");
            try
            {
                var panes = Json.Object(ReadSettingsJson(System.IO.Path.Combine(ServiceClient.Root, "settings.json")), "panes");
                return AppSettings.NormalizeDock(Json.String(panes, "workspaceDock"), "left");
            }
            catch (Exception) { return "left"; }
        }

        internal static string ReadHistoryDock()
        {
            AppSettings snapshot;
            lock (Gate) snapshot = cached;
            if (snapshot != null) return AppSettings.NormalizeDock(snapshot.HistoryDock, "right");
            try
            {
                var panes = Json.Object(ReadSettingsJson(System.IO.Path.Combine(ServiceClient.Root, "settings.json")), "panes");
                return AppSettings.NormalizeDock(Json.String(panes, "historyDock"), "right");
            }
            catch (Exception) { return "right"; }
        }

        internal static string ReadTabsPosition()
        {
            AppSettings snapshot;
            lock (Gate) snapshot = cached;
            if (snapshot != null) return AppSettings.NormalizeTabsPosition(snapshot.TabsPosition);
            try
            {
                var panes = Json.Object(ReadSettingsJson(System.IO.Path.Combine(ServiceClient.Root, "settings.json")), "panes");
                return AppSettings.NormalizeTabsPosition(Json.String(panes, "tabsPosition"));
            }
            catch (Exception) { return "sidebar"; }
        }

        internal static bool ReadHideSingleTopTab()
        {
            AppSettings snapshot;
            lock (Gate) snapshot = cached;
            if (snapshot != null) return snapshot.HideSingleTopTab;
            try
            {
                var panes = Json.Object(ReadSettingsJson(System.IO.Path.Combine(ServiceClient.Root, "settings.json")), "panes");
                return Json.Bool(panes, "hideSingleTopTab");
            }
            catch (Exception) { return false; }
        }

        internal static void ReadWorkspaceLayout(out string order, out int split, out bool hideTabs)
        {
            AppSettings snapshot;
            lock (Gate) snapshot = cached;
            if (snapshot != null)
            {
                order = AppSettings.NormalizeWorkspaceOrder(snapshot.WorkspaceOrder);
                split = AppSettings.ClampPaneSplit(snapshot.WorkspaceSplit, AppSettings.DefaultWorkspaceSplit);
                hideTabs = AppSettings.NormalizeTabsPosition(snapshot.TabsPosition) == "top";
                return;
            }
            order = "files-first";
            split = AppSettings.DefaultWorkspaceSplit;
            hideTabs = false;
            try
            {
                var panes = Json.Object(ReadSettingsJson(System.IO.Path.Combine(ServiceClient.Root, "settings.json")), "panes");
                if (panes == null) return;
                order = AppSettings.NormalizeWorkspaceOrder(Json.String(panes, "workspaceOrder"));
                if (panes.ContainsKey("workspaceSplit"))
                    split = AppSettings.ClampPaneSplit(Json.Int(panes, "workspaceSplit"), AppSettings.DefaultWorkspaceSplit);
                hideTabs = AppSettings.NormalizeTabsPosition(Json.String(panes, "tabsPosition")) == "top";
            }
            catch (Exception) { }
        }

        internal static void ReadHistoryLayout(out string order, out int split)
        {
            AppSettings snapshot;
            lock (Gate) snapshot = cached;
            if (snapshot != null)
            {
                order = AppSettings.NormalizeHistoryOrder(snapshot.HistoryOrder);
                split = AppSettings.ClampPaneSplit(snapshot.HistorySplit, AppSettings.DefaultHistorySplit);
                return;
            }
            order = "review-first";
            split = AppSettings.DefaultHistorySplit;
            try
            {
                var panes = Json.Object(ReadSettingsJson(System.IO.Path.Combine(ServiceClient.Root, "settings.json")), "panes");
                if (panes == null) return;
                order = AppSettings.NormalizeHistoryOrder(Json.String(panes, "historyOrder"));
                if (panes.ContainsKey("historySplit"))
                    split = AppSettings.ClampPaneSplit(Json.Int(panes, "historySplit"), AppSettings.DefaultHistorySplit);
            }
            catch (Exception) { }
        }

        // Updates the in-memory pane layout immediately and persists asynchronously to the kernel.
        internal static void SavePaneLayout(string workspaceOrder = null, int? workspaceSplit = null,
            string historyOrder = null, int? historySplit = null)
        {
            var panesPatch = new Dictionary<string, object>();
            lock (Gate)
            {
                if (workspaceOrder != null)
                {
                    var normalized = AppSettings.NormalizeWorkspaceOrder(workspaceOrder);
                    panesPatch["workspaceOrder"] = normalized;
                    if (cached != null) cached.WorkspaceOrder = normalized;
                }
                if (workspaceSplit.HasValue)
                {
                    var clamped = AppSettings.ClampPaneSplit(workspaceSplit.Value, AppSettings.DefaultWorkspaceSplit);
                    panesPatch["workspaceSplit"] = clamped;
                    if (cached != null) cached.WorkspaceSplit = clamped;
                }
                if (historyOrder != null)
                {
                    var normalized = AppSettings.NormalizeHistoryOrder(historyOrder);
                    panesPatch["historyOrder"] = normalized;
                    if (cached != null) cached.HistoryOrder = normalized;
                }
                if (historySplit.HasValue)
                {
                    var clamped = AppSettings.ClampPaneSplit(historySplit.Value, AppSettings.DefaultHistorySplit);
                    panesPatch["historySplit"] = clamped;
                    if (cached != null) cached.HistorySplit = clamped;
                }
            }
            if (panesPatch.Count == 0) return;
            var overrideHook = PersistPaneLayoutOverride;
            if (overrideHook != null)
            {
                overrideHook(panesPatch);
                return;
            }
            System.Threading.Tasks.Task.Run(() =>
            {
                try { Save(ServiceClient.Args("panes", panesPatch)); }
                catch (Exception error) { AppPaths.LogError("save pane layout: " + error.Message); }
            });
        }

        private static Dictionary<string, object> ReadSettingsJson(string file)
        {
            if (String.IsNullOrEmpty(file) || !System.IO.File.Exists(file)) return null;
            return new System.Web.Script.Serialization.JavaScriptSerializer()
                .DeserializeObject(System.IO.File.ReadAllText(file)) as Dictionary<string, object>;
        }

        private static AppSettings Remember(AppSettings settings)
        {
            lock (Gate) cached = settings;
            if (settings != null)
            {
                UiLanguage.Apply(settings.EffectiveLanguage);
                PaneTheme.Preference = String.IsNullOrEmpty(settings.Theme) ? "auto" : settings.Theme;
            }
            return settings;
        }

        private static void MigrateLegacy(ServiceClient client)
        {
            var legacy = AiCommitSettings.LoadLegacy();
            var beta = UpdatePreferences.LegacyIncludeBeta();
            if (legacy == null && beta == null) return;
            var current = client.GetSettings();
            var patch = new Dictionary<string, object>();
            var legacyUsable = legacy != null && (!String.IsNullOrEmpty(legacy.BaseUrl) || !String.IsNullOrEmpty(legacy.ApiKey));
            if (legacyUsable && String.IsNullOrEmpty(current.AiBaseUrl) && !current.HasApiKey)
                patch["ai"] = ServiceClient.Args("baseUrl", legacy.BaseUrl, "model", legacy.Model, "style", legacy.Style, "apiKey", legacy.ApiKey ?? "");
            if (beta == true && !current.BetaUpdates) patch["updates"] = ServiceClient.Args("beta", true);
            if (patch.Count > 0) client.SaveSettings(patch);
            if (legacy != null) AiCommitSettings.DeleteLegacy();
            if (beta != null) UpdatePreferences.DeleteLegacyIncludeBeta();
        }
    }
}
