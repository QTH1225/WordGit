// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WordGit
{
    internal enum SettingsPage { General, Ai, Storage, Updates }

    // What the settings dialog needs from the running add-in (VersionWorkflow provides it).
    internal interface ISettingsHost
    {
        string DataDirectory();
        bool CanMoveDataDirectory { get; }
        // Opens the data-directory dialog and starts the migration in the background.
        void MoveDataDirectory(IWin32Window owner);
        // Writes the redacted diagnostics package and returns its path.
        string ExportDiagnostics();
        void OpenLogs(IWin32Window owner);
    }

    // One place for every WordGit option, shared with WPS through the kernel's settings
    // (crates/wordgit/src/settings.rs): language and commit signature, AI summary, data
    // directory, updates and diagnostics.
    internal sealed class SettingsDialog : Form
    {
        private static readonly Regex EmailPattern = new Regex(@"^[^\s@<>""]+@[^\s@<>""]+\.[^\s@<>"".]+$", RegexOptions.Compiled);
        private static readonly int[] MinuteChoices = { 15, 30, 45, 60, 90, 120, 180, 240 };

        // Set by the add-in when it starts; dialogs opened before that have no storage actions.
        internal static ISettingsHost Host;

        private readonly AppSettings current;
        private readonly ISettingsHost host;
        private readonly ListBox navigation = new ListBox { Name = "settingsNav", Dock = DockStyle.Fill, IntegralHeight = false, Margin = new Padding(0, 0, 12, 0) };
        private readonly List<Panel> pages = new List<Panel>();
        private readonly List<Label> wrapped = new List<Label>();

        private readonly ComboBox languagePicker = new ThemedComboBox { Name = "settingsLanguage", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
        private readonly TextBox authorName = new TextBox { Name = "authorName", Dock = DockStyle.Top, MaxLength = 120 };
        private readonly TextBox authorEmail = new TextBox { Name = "authorEmail", Dock = DockStyle.Top, MaxLength = 200 };
        private readonly CheckBox reminderEnabled = new CheckBox { Name = "reminderEnabled", AutoSize = true, Margin = new Padding(0, 4, 0, 4) };
        private readonly ComboBox reminderMinutes = new ThemedComboBox { Name = "reminderMinutes", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };

        private readonly ComboBox presetPicker = new ThemedComboBox { Name = "aiPreset", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
        private readonly TextBox baseUrlBox = new TextBox { Name = "aiBaseUrl", Dock = DockStyle.Top, MaxLength = 400 };
        private readonly TextBox modelBox = new TextBox { Name = "aiModel", Dock = DockStyle.Top, MaxLength = 150 };
        private readonly TextBox apiKeyBox = new TextBox { Name = "apiKey", Dock = DockStyle.Fill, MaxLength = 400, UseSystemPasswordChar = true, AccessibleName = "API Key" };
        private readonly CheckBox showKey = new CheckBox { Name = "showApiKey", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(8, 3, 0, 0) };
        private readonly ComboBox stylePicker = new ThemedComboBox { Name = "aiStyle", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
        private Label keyKept;
        private bool clearAi, applyingPreset;
        private readonly Label testStatus = new Label { Name = "aiTestStatus", AutoSize = true, Visible = false, Margin = new Padding(0, 6, 0, 0) };
        private Button testButton;
        private System.Threading.CancellationTokenSource testCancel;

        private readonly TextBox dataDirectory = new TextBox { Name = "settingsDataDirectory", ReadOnly = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0) };
        private readonly CheckBox betaUpdates = new CheckBox { Name = "betaUpdates", AutoSize = true, Margin = new Padding(0, 4, 0, 4) };
        private readonly Label diagnosticsStatus = new Label { Name = "diagnosticsStatus", AutoSize = true, Visible = false, Margin = new Padding(0, 8, 0, 0) };
        private readonly LinkLabel openExported = new LinkLabel { Name = "openDiagnosticsFolder", AutoSize = true, Visible = false, Margin = new Padding(0, 4, 0, 0) };
        private string exportedFile;

        // Replaceable by tests: sends the patch and returns the saved settings.
        internal Func<Dictionary<string, object>, AppSettings> SaveSettings = SharedSettings.Save;
        // Replaceable by tests: shows a validation message (a message box by default).
        internal Action<string> Warning = null;

        internal AppSettings Saved { get; private set; }

        private sealed class Choice
        {
            internal readonly string Value, Label;
            internal Choice(string value, string label) { Value = value; Label = label; }
            public override string ToString() { return Label; }
        }

        internal SettingsDialog(AppSettings current, SettingsPage page = SettingsPage.General, ISettingsHost host = null)
        {
            this.current = current ?? new AppSettings();
            this.host = host;
            Text = UiText.SettingsTitle;
            Font = DialogLayout.UiFont;
            AutoScaleMode = AutoScaleMode.Font;
            if (DialogLayout.AppIcon != null) Icon = DialogLayout.AppIcon;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(DialogLayout.ScaleWidth(720, Font), DialogLayout.ScaleWidth(480, Font));
            MinimumSize = new Size(DialogLayout.ScaleWidth(560, Font), DialogLayout.ScaleWidth(380, Font));

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(14, 14, 14, 10) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, DialogLayout.ScaleWidth(150, Font)));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            navigation.Items.AddRange(new object[] { UiText.SettingsTabGeneral, UiText.SettingsTabAi, UiText.SettingsTabStorage, UiText.SettingsTabUpdates });
            navigation.AccessibleName = UiText.SettingsTitle;
            root.Controls.Add(navigation, 0, 0);

            var pageHost = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };
            root.Controls.Add(pageHost, 1, 0);
            pages.Add(BuildGeneral());
            pages.Add(BuildAi());
            pages.Add(BuildStorage());
            pages.Add(BuildUpdates());
            foreach (var panel in pages) pageHost.Controls.Add(panel);

            var buttons = DialogLayout.Buttons(true);
            buttons.Margin = new Padding(0, 10, 0, 0);
            var cancel = DialogLayout.Button(UiText.CommonCancel);
            cancel.DialogResult = DialogResult.Cancel;
            var save = DialogLayout.Button(UiText.SettingsSave);
            save.Name = "saveSettings";
            DialogTheme.MarkPrimary(save);
            save.Click += (sender, args) => Accept();
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(save);
            root.Controls.Add(buttons, 0, 1);
            root.SetColumnSpan(buttons, 2);
            CancelButton = cancel;

            navigation.SelectedIndexChanged += (sender, args) => ShowPage(navigation.SelectedIndex);
            navigation.SelectedIndex = (int)page;
            pageHost.SizeChanged += (sender, args) => Wrap(pageHost.ClientSize.Width);
            Shown += (sender, args) => Wrap(pageHost.ClientSize.Width);
            DialogLayout.UseCrispText(this);
        }

        internal void ShowPage(int index)
        {
            if (index < 0 || index >= pages.Count) return;
            if (navigation.SelectedIndex != index) navigation.SelectedIndex = index;
            for (var i = 0; i < pages.Count; i++) pages[i].Visible = i == index;
        }

        private void Wrap(int width)
        {
            var limit = Math.Max(120, width - SystemInformation.VerticalScrollBarWidth - 8);
            foreach (var label in wrapped) label.MaximumSize = new Size(limit, 0);
        }

        // ---- pages ----

        private TableLayoutPanel NewPage(string name)
        {
            var container = new Panel { Name = name, Dock = DockStyle.Fill, AutoScroll = true, Visible = false, Margin = new Padding(0) };
            var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Margin = new Padding(0) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            container.Controls.Add(layout);
            layout.Tag = container;
            return layout;
        }

        private static Panel PageOf(TableLayoutPanel layout) { return (Panel)layout.Tag; }

        private static void Add(TableLayoutPanel layout, Control control)
        {
            layout.RowCount++;
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(control, 0, layout.RowCount - 1);
        }

        private Label Heading(string text)
        {
            var label = DialogLayout.Label(text);
            label.Font = new Font(Font, FontStyle.Bold);
            label.Margin = new Padding(0, 10, 0, 4);
            return label;
        }

        private Label Note(string text)
        {
            var label = DialogLayout.Label(text);
            DialogTheme.MarkMuted(label);
            label.Margin = new Padding(0, 2, 0, 6);
            wrapped.Add(label);
            return label;
        }

        private static Label Field(string text)
        {
            var label = DialogLayout.Label(text);
            label.Margin = new Padding(0, 6, 0, 2);
            return label;
        }

        private Panel BuildGeneral()
        {
            var layout = NewPage("settingsGeneral");
            Add(layout, Field(UiText.SettingsLanguage));
            languagePicker.AccessibleName = UiText.SettingsLanguage;
            languagePicker.Items.Add(new Choice("auto", UiText.SettingsLanguageAuto));
            var codes = current.Languages != null && current.Languages.Length > 0 ? current.Languages : UiLanguage.Codes;
            foreach (var code in codes) languagePicker.Items.Add(new Choice(code, NativeName(code)));
            languagePicker.SelectedIndex = Math.Max(0, IndexOf(languagePicker, current.Language));
            Add(layout, languagePicker);
            Add(layout, Note(UiText.SettingsLanguageRestart));

            Add(layout, Heading(UiText.SettingsAuthorHeading));
            Add(layout, Field(UiText.SettingsAuthorName));
            authorName.Text = current.AuthorName;
            authorName.AccessibleName = UiText.SettingsAuthorName;
            Add(layout, authorName);
            Add(layout, Field(UiText.SettingsAuthorEmail));
            authorEmail.Text = current.AuthorEmail;
            authorEmail.AccessibleName = UiText.SettingsAuthorEmail;
            Add(layout, authorEmail);
            Add(layout, Note(UiText.SettingsAuthorNote));

            Add(layout, Heading(UiText.SettingsReminderHeading));
            reminderEnabled.Text = UiText.SettingsReminderEnabled;
            reminderEnabled.Checked = current.ReminderEnabled;
            Add(layout, reminderEnabled);
            Add(layout, Field(UiText.SettingsReminderMinutes));
            reminderMinutes.AccessibleName = UiText.SettingsReminderMinutes;
            var minutes = MinuteChoices.Where(value => value >= current.MinReminderMinutes && value <= current.MaxReminderMinutes).ToList();
            if (!minutes.Contains(current.ReminderMinutes) && current.ReminderMinutes > 0) minutes.Add(current.ReminderMinutes);
            minutes.Sort();
            foreach (var value in minutes) reminderMinutes.Items.Add(new Choice(value.ToString(System.Globalization.CultureInfo.InvariantCulture), value.ToString(System.Globalization.CultureInfo.CurrentCulture)));
            reminderMinutes.SelectedIndex = Math.Max(0, IndexOf(reminderMinutes, current.ReminderMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            reminderMinutes.Enabled = reminderEnabled.Checked;
            reminderEnabled.CheckedChanged += (sender, args) => reminderMinutes.Enabled = reminderEnabled.Checked;
            Add(layout, reminderMinutes);
            return PageOf(layout);
        }

        private Panel BuildAi()
        {
            var layout = NewPage("settingsAi");
            var intro = DialogLayout.Label(UiText.SettingsAiIntro);
            wrapped.Add(intro);
            Add(layout, intro);

            Add(layout, Field(UiText.AiPreset));
            presetPicker.AccessibleName = UiText.AiPreset;
            foreach (var preset in AiCommitSettings.Presets) presetPicker.Items.Add(preset);
            presetPicker.SelectedIndex = MatchPresetIndex(current.AiBaseUrl);
            presetPicker.SelectedIndexChanged += (sender, args) =>
            {
                if (applyingPreset) return;
                var preset = presetPicker.SelectedItem as AiPreset;
                if (preset == null || String.IsNullOrEmpty(preset.BaseUrl)) return;
                applyingPreset = true;
                try { baseUrlBox.Text = preset.BaseUrl; modelBox.Text = preset.Model; }
                finally { applyingPreset = false; }
            };
            Add(layout, presetPicker);

            Add(layout, Field(UiText.AiBaseUrl));
            baseUrlBox.AccessibleName = UiText.AiBaseUrl;
            baseUrlBox.Text = current.AiBaseUrl;
            Add(layout, baseUrlBox);
            Add(layout, Field(UiText.AiModel));
            modelBox.AccessibleName = UiText.AiModel;
            modelBox.Text = current.AiModel;
            Add(layout, modelBox);

            Add(layout, Field(UiText.SettingsApiKey));
            var keyRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
            keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            showKey.Text = UiText.SettingsShowKey;
            showKey.CheckedChanged += (sender, args) => apiKeyBox.UseSystemPasswordChar = !showKey.Checked;
            keyRow.Controls.Add(apiKeyBox, 0, 0);
            keyRow.Controls.Add(showKey, 1, 0);
            Add(layout, keyRow);
            keyKept = Note(UiText.SettingsApiKeyKept);
            keyKept.Name = "apiKeyKept";
            keyKept.Visible = current.HasApiKey;
            Add(layout, keyKept);

            Add(layout, Field(UiText.AiStyle));
            stylePicker.AccessibleName = UiText.AiStyle;
            stylePicker.Items.Add(UiText.AiStyleDetailed);
            stylePicker.Items.Add(UiText.AiStyleConcise);
            stylePicker.SelectedIndex = current.AiStyle == "concise" ? 1 : 0;
            Add(layout, stylePicker);

            var clear = DialogLayout.Button(UiText.AiClear);
            clear.Name = "clearAiSettings";
            clear.Margin = new Padding(0, 0, 6, 4);
            clear.Click += (sender, args) =>
            {
                clearAi = true;
                applyingPreset = true;
                try { presetPicker.SelectedIndex = 0; } finally { applyingPreset = false; }
                baseUrlBox.Text = modelBox.Text = apiKeyBox.Text = "";
                stylePicker.SelectedIndex = 0;
                keyKept.Visible = false;
                testStatus.Visible = false;
            };
            testButton = DialogLayout.Button(UiText.AiTestButton);
            testButton.Name = "testAiConnection";
            testButton.Margin = new Padding(0, 0, 6, 4);
            testButton.Click += async (sender, args) => await TestConnectionAsync();
            var aiActions = DialogLayout.Buttons(false);
            aiActions.Margin = new Padding(0, 10, 0, 0);
            aiActions.WrapContents = true;
            aiActions.Controls.Add(clear);
            aiActions.Controls.Add(testButton);
            Add(layout, aiActions);
            wrapped.Add(testStatus);
            Add(layout, testStatus);
            Add(layout, Note(current.SecretProtection == "dpapi" ? UiText.SettingsAiPrivacy : UiText.SettingsAiPrivacyFile));
            FormClosed += (sender, args) =>
            {
                if (testCancel != null) { testCancel.Cancel(); testCancel.Dispose(); testCancel = null; }
            };
            return PageOf(layout);
        }

        // Sends a tiny request with the values as typed; an empty key field uses the stored key.
        internal async Task TestConnectionAsync()
        {
            if (testCancel != null) { testCancel.Cancel(); testCancel.Dispose(); }
            testCancel = new System.Threading.CancellationTokenSource();
            var token = testCancel.Token;
            var candidate = new AiCommitSettings
            {
                BaseUrl = baseUrlBox.Text.Trim(),
                Model = modelBox.Text.Trim(),
                ApiKey = apiKeyBox.Text.Trim(),
                Style = stylePicker.SelectedIndex == 1 ? "concise" : "detailed"
            };
            var useStoredKey = candidate.ApiKey.Length == 0 && current.HasApiKey && !clearAi;
            testButton.Enabled = false;
            testButton.Text = UiText.AiTesting;
            testStatus.ForeColor = PaneTheme.Current().MutedInk;
            testStatus.Text = UiText.AiTestSending;
            testStatus.Visible = true;
            try
            {
                if (useStoredKey) candidate.ApiKey = await Task.Run(() => ServiceClient.Connect().ApiKey());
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
                    testButton.Text = UiText.AiTestButton;
                }
            }
        }

        private Panel BuildStorage()
        {
            var layout = NewPage("settingsStorage");
            Add(layout, Field(UiText.DataDirectoryLabel));
            var row = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            dataDirectory.AccessibleName = UiText.DataDirectoryLabel;
            dataDirectory.Text = SafeDataDirectory();
            var move = DialogLayout.Button(UiText.DataDirectoryMove);
            move.Name = "changeDataDirectory";
            move.Margin = new Padding(8, 0, 0, 0);
            move.Enabled = host != null && host.CanMoveDataDirectory;
            move.Click += (sender, args) =>
            {
                if (host == null) return;
                try { host.MoveDataDirectory(this); }
                catch (Exception error) { ShowError(error); }
                dataDirectory.Text = SafeDataDirectory();
            };
            row.Controls.Add(dataDirectory, 0, 0);
            row.Controls.Add(move, 1, 0);
            Add(layout, row);
            Add(layout, Note(UiText.SettingsStorageNote));
            return PageOf(layout);
        }

        private Panel BuildUpdates()
        {
            var layout = NewPage("settingsUpdates");
            Add(layout, Heading(UiText.SettingsUpdatesHeading));
            betaUpdates.Text = UiText.AboutBetaUpdates;
            betaUpdates.Checked = current.BetaUpdates;
            Add(layout, betaUpdates);

            Add(layout, Heading(UiText.SettingsDiagnosticsHeading));
            Add(layout, Note(UiText.SettingsDiagnosticsNote));
            var tools = DialogLayout.Buttons(false);
            tools.Margin = new Padding(0, 4, 0, 0);
            tools.WrapContents = true;
            var export = DialogLayout.Button(UiText.DiagnosticsExport);
            export.Name = "exportDiagnostics";
            export.Enabled = host != null;
            export.Click += async (sender, args) => await ExportDiagnosticsAsync(export);
            var logs = DialogLayout.Button(UiText.AboutOpenLogs);
            logs.Name = "openLogs";
            logs.Click += (sender, args) => { if (host != null) host.OpenLogs(this); else Diagnostics.OpenLogDirectory(this); };
            tools.Controls.Add(export);
            tools.Controls.Add(logs);
            Add(layout, tools);
            DialogTheme.MarkMuted(diagnosticsStatus);
            wrapped.Add(diagnosticsStatus);
            Add(layout, diagnosticsStatus);
            openExported.Text = UiText.DiagnosticsOpenFolder;
            openExported.LinkClicked += (sender, args) => RevealFile(exportedFile);
            Add(layout, openExported);
            return PageOf(layout);
        }

        internal async Task ExportDiagnosticsAsync(Button button)
        {
            if (host == null) return;
            if (button != null) button.Enabled = false;
            diagnosticsStatus.Text = UiText.DiagnosticsExporting;
            diagnosticsStatus.Visible = true;
            openExported.Visible = false;
            try
            {
                var file = await Task.Run(() => host.ExportDiagnostics());
                if (IsDisposed) return;
                exportedFile = file;
                diagnosticsStatus.Text = UiText.Format(UiText.DiagnosticsExported, file);
                openExported.Visible = !String.IsNullOrEmpty(file);
            }
            catch (Exception error)
            {
                if (!IsDisposed) diagnosticsStatus.Text = Diagnostics.FormatUserError(error);
            }
            finally
            {
                if (button != null && !button.IsDisposed) button.Enabled = true;
            }
        }

        private static void RevealFile(string file)
        {
            if (String.IsNullOrEmpty(file)) return;
            try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + file + "\"") { UseShellExecute = true }); }
            catch (Exception error) { AppPaths.LogError("reveal diagnostics: " + error.Message); }
        }

        // ---- saving ----

        // The settings/set body for the current input, or null after telling the user what is wrong.
        internal Dictionary<string, object> BuildPatch()
        {
            var email = authorEmail.Text.Trim();
            if (email.Length != 0 && !EmailPattern.IsMatch(email))
            {
                Warn(SettingsPage.General, authorEmail, UiText.SettingsAuthorEmailInvalid);
                return null;
            }
            var url = baseUrlBox.Text.Trim();
            var model = modelBox.Text.Trim();
            var key = apiKeyBox.Text.Trim();
            var anyAi = url.Length != 0 || model.Length != 0 || key.Length != 0;
            if (anyAi)
            {
                if (url.Length == 0) { Warn(SettingsPage.Ai, baseUrlBox, UiText.SettingsNeedBaseUrl); return null; }
                try { CommitAssistant.ResolveChatEndpoint(url); }
                catch (InvalidOperationException error) { Warn(SettingsPage.Ai, baseUrlBox, error.Message); return null; }
                if (model.Length == 0) { Warn(SettingsPage.Ai, modelBox, UiText.SettingsNeedModel); return null; }
                var keyStored = current.HasApiKey && !clearAi;
                if (!AiCommitSettings.CheckLocalEndpoint(url) && key.Length == 0 && !keyStored)
                {
                    Warn(SettingsPage.Ai, apiKeyBox, UiText.SettingsNeedApiKey);
                    return null;
                }
            }
            var language = languagePicker.SelectedItem as Choice;
            var minutes = reminderMinutes.SelectedItem as Choice;
            var ai = ServiceClient.Args("baseUrl", url, "model", model, "style", stylePicker.SelectedIndex == 1 ? "concise" : "detailed");
            if (clearAi) ai["clear"] = true;
            if (key.Length != 0) ai["apiKey"] = key;
            var reminder = ServiceClient.Args("enabled", reminderEnabled.Checked);
            if (minutes != null) reminder["minutes"] = Int32.Parse(minutes.Value, System.Globalization.CultureInfo.InvariantCulture);
            return ServiceClient.Args(
                "language", language == null ? "auto" : language.Value,
                "author", ServiceClient.Args("name", authorName.Text.Trim(), "email", email),
                "reminder", reminder,
                "updates", ServiceClient.Args("beta", betaUpdates.Checked),
                "ai", ai);
        }

        internal bool Accept()
        {
            var patch = BuildPatch();
            if (patch == null) return false;
            try
            {
                Saved = SaveSettings(patch);
                DialogResult = DialogResult.OK;
                return true;
            }
            catch (Exception error)
            {
                ShowError(error);
                return false;
            }
        }

        private void Warn(SettingsPage page, Control field, string message)
        {
            ShowPage((int)page);
            if (Warning != null) Warning(message);
            else ThemedMessageBox.Show(this, message, "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            field.Focus();
        }

        private void ShowError(Exception error)
        {
            AppPaths.LogError("settings: " + error);
            ThemedMessageBox.Show(this, Diagnostics.FormatUserError(error), "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private string SafeDataDirectory()
        {
            try { return host == null ? "" : host.DataDirectory() ?? ""; }
            catch (Exception error) { AppPaths.LogError("data directory: " + error.Message); return ""; }
        }

        // Language names in their own language, so the choice is readable whatever is shown now.
        private static string NativeName(string code)
        {
            switch (code)
            {
                case "zh-CN": return "简体中文";
                case "en": return "English";
                default: return code;
            }
        }

        private static int IndexOf(ComboBox picker, string value)
        {
            for (var i = 0; i < picker.Items.Count; i++)
            {
                var choice = picker.Items[i] as Choice;
                if (choice != null && String.Equals(choice.Value, value, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        private static int MatchPresetIndex(string baseUrl)
        {
            var trimmed = (baseUrl ?? "").Trim().TrimEnd('/');
            for (var i = 0; i < AiCommitSettings.Presets.Length - 1; i++)
                if (String.Equals(AiCommitSettings.Presets[i].BaseUrl, trimmed, StringComparison.OrdinalIgnoreCase)) return i;
            return String.IsNullOrEmpty(trimmed) ? 0 : AiCommitSettings.Presets.Length - 1;
        }

        // Reads the settings from the kernel and shows the dialog; true when the user saved.
        internal static bool ShowSettings(IWin32Window owner, SettingsPage page)
        {
            var settings = SharedSettings.Load();
            using (var dialog = new SettingsDialog(settings, page, Host))
                return dialog.ShowDialog(owner) == DialogResult.OK;
        }
    }
}
