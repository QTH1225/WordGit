// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace WordGit
{
    // settings/get of the kernel (crates/wordgit/src/settings.rs): one configuration for Word and
    // WPS. The API key itself is not part of it; HasApiKey tells whether one is stored.
    internal sealed class AppSettings
    {
        internal string Language = "auto", EffectiveLanguage = "zh-CN";
        internal string[] Languages = new string[0];
        internal string AuthorName = "", AuthorEmail = "";
        internal string AiBaseUrl = "", AiModel = "", AiStyle = "detailed";
        internal bool HasApiKey, BetaUpdates, ReminderEnabled = true;
        internal int ReminderMinutes = 60, MinReminderMinutes = 5, MaxReminderMinutes = 1440;
        // "dpapi" on Windows: the kernel encrypts the key for the current Windows user.
        internal string SecretProtection = "dpapi";

        internal static AppSettings From(Dictionary<string, object> value)
        {
            if (value == null) return new AppSettings();
            var author = Json.Object(value, "author");
            var ai = Json.Object(value, "ai");
            var updates = Json.Object(value, "updates");
            var reminder = Json.Object(value, "reminder");
            return new AppSettings
            {
                Language = Json.String(value, "language") ?? "auto",
                EffectiveLanguage = Json.String(value, "effectiveLanguage") ?? UiLanguage.Code,
                Languages = Json.Strings(value, "languages"),
                AuthorName = Json.String(author, "name") ?? "",
                AuthorEmail = Json.String(author, "email") ?? "",
                AiBaseUrl = Json.String(ai, "baseUrl") ?? "",
                AiModel = Json.String(ai, "model") ?? "",
                AiStyle = Json.String(ai, "style") ?? "detailed",
                HasApiKey = Json.Bool(ai, "hasApiKey"),
                BetaUpdates = Json.Bool(updates, "beta"),
                ReminderEnabled = Json.Bool(reminder, "enabled"),
                ReminderMinutes = Json.Int(reminder, "minutes"),
                MinReminderMinutes = Math.Max(1, Json.Int(reminder, "minMinutes")),
                MaxReminderMinutes = Math.Max(1, Json.Int(reminder, "maxMinutes")),
                SecretProtection = Json.String(value, "secretProtection") ?? "dpapi",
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

        // The cached settings, read from the kernel the first time; null when it cannot be reached.
        internal static AppSettings Current
        {
            get
            {
                lock (Gate) if (cached != null) return cached;
                return Reload();
            }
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

        private static AppSettings Remember(AppSettings settings)
        {
            lock (Gate) cached = settings;
            if (settings != null) UiLanguage.Apply(settings.EffectiveLanguage);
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
