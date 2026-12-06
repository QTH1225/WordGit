// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

namespace WordGit
{
    // The interface language of the Word add-in. The setting lives in the kernel's settings.json
    // (shared with WPS, see crates/wordgit/src/settings.rs): "auto" follows Windows' display
    // language, otherwise it is one of Codes (i18n folders, generated in UiText.g.cs). It is read
    // straight from the file at startup because the ribbon text is needed before the kernel runs;
    // WORDGIT_LANGUAGE overrides it (tests). Changing the language takes full effect after Word
    // restarts; the dialogs opened later already use the new one.
    internal static partial class UiLanguage
    {
        private static int index = -1;

        internal static int Index
        {
            get
            {
                if (index < 0) index = Resolve(ReadSetting());
                return index;
            }
        }

        internal static string Code { get { return Codes[Index]; } }

        internal static bool IsEnglish { get { return Code == "en"; } }

        // Applies a language code reported by the kernel (settings/get effectiveLanguage).
        internal static void Apply(string code)
        {
            if (!String.IsNullOrEmpty(Environment.GetEnvironmentVariable("WORDGIT_LANGUAGE"))) return;
            index = Resolve(code);
        }

        internal static int Resolve(string setting)
        {
            var forced = Environment.GetEnvironmentVariable("WORDGIT_LANGUAGE");
            if (!String.IsNullOrWhiteSpace(forced)) setting = forced;
            var wanted = String.IsNullOrWhiteSpace(setting) || String.Equals(setting.Trim(), "auto", StringComparison.OrdinalIgnoreCase)
                ? CultureInfo.CurrentUICulture.Name : setting.Trim();
            for (var i = 0; i < Codes.Length; i++)
                if (String.Equals(Codes[i], wanted, StringComparison.OrdinalIgnoreCase)) return i;
            var prefix = wanted.Split('-', '_')[0];
            for (var i = 0; i < Codes.Length; i++)
                if (String.Equals(Codes[i].Split('-')[0], prefix, StringComparison.OrdinalIgnoreCase)) return i;
            var english = Array.IndexOf(Codes, "en");
            return english >= 0 ? english : 0;
        }

        private static string ReadSetting()
        {
            try
            {
                var file = Path.Combine(ServiceClient.Root, "settings.json");
                if (!File.Exists(file)) return "auto";
                var value = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(file)) as System.Collections.Generic.Dictionary<string, object>;
                object language;
                return value != null && value.TryGetValue("language", out language) && language is string ? (string)language : "auto";
            }
            catch (Exception) { return "auto"; }
        }
    }
}
