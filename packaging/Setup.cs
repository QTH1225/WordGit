using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WordGitSetup
{
    internal static class SetupTheme
    {
        private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
        private const int DwmwaUseImmersiveDarkMode = 20;

        internal static bool IsSystemDark()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key == null) return false;
                    var value = key.GetValue("AppsUseLightTheme");
                    if (value is int) return (int)value == 0;
                    if (value != null) return Convert.ToInt32(value) == 0;
                }
            }
            catch (Exception) { }
            return false;
        }

        internal static Font CreateUiFont()
        {
            var fallback = SystemFonts.MessageBoxFont;
            var size = fallback == null ? 9f : fallback.SizeInPoints;
            try
            {
                var preferred = new Font("Microsoft YaHei UI", size, FontStyle.Regular, GraphicsUnit.Point);
                if (String.Equals(preferred.Name, "Microsoft YaHei UI", StringComparison.OrdinalIgnoreCase))
                    return preferred;
                preferred.Dispose();
            }
            catch (ArgumentException) { }
            return fallback ?? Control.DefaultFont;
        }

        internal static void Apply(Form form, Button primaryButton, Label mutedLabel = null)
        {
            var dark = IsSystemDark();
            var canvas = dark ? Color.FromArgb(30, 30, 30) : Color.FromArgb(245, 247, 250);
            var surface = dark ? Color.FromArgb(38, 38, 38) : Color.White;
            var ink = dark ? Color.FromArgb(236, 236, 236) : Color.FromArgb(24, 34, 48);
            var muted = dark ? Color.FromArgb(164, 170, 178) : Color.FromArgb(95, 108, 124);
            var accent = dark ? Color.FromArgb(100, 162, 248) : Color.FromArgb(37, 99, 194);
            var primaryBg = dark ? Color.FromArgb(43, 116, 214) : Color.FromArgb(34, 103, 193);
            var primaryHover = dark ? Color.FromArgb(56, 130, 228) : Color.FromArgb(27, 89, 173);
            var btnBg = dark ? Color.FromArgb(52, 52, 52) : Color.White;
            var btnHover = dark ? Color.FromArgb(66, 66, 66) : Color.FromArgb(238, 242, 248);
            var btnBorder = dark ? Color.FromArgb(80, 80, 80) : Color.FromArgb(203, 213, 225);

            form.BackColor = canvas;
            form.ForeColor = ink;
            form.HandleCreated += (sender, args) => ApplyTitleBar(form, dark);
            form.Shown += (sender, args) => ApplyTitleBar(form, dark);
            if (form.IsHandleCreated) ApplyTitleBar(form, dark);

            ApplyTree(form, primaryButton, mutedLabel, dark, canvas, surface, ink, muted, accent, primaryBg, primaryHover, btnBg, btnHover, btnBorder);
        }

        private static void ApplyTree(Control parent, Button primaryButton, Label mutedLabel, bool dark,
            Color canvas, Color surface, Color ink, Color muted, Color accent,
            Color primaryBg, Color primaryHover, Color btnBg, Color btnHover, Color btnBorder)
        {
            foreach (Control child in parent.Controls)
            {
                var button = child as Button;
                if (button != null)
                {
                    var isPrimary = ReferenceEquals(button, primaryButton);
                    button.UseCompatibleTextRendering = false;
                    button.UseVisualStyleBackColor = false;
                    button.FlatStyle = FlatStyle.Flat;
                    button.FlatAppearance.BorderSize = 1;
                    Action sync = () =>
                    {
                        if (button.Enabled)
                        {
                            button.BackColor = isPrimary ? primaryBg : btnBg;
                            button.ForeColor = isPrimary ? Color.White : ink;
                            button.FlatAppearance.BorderColor = isPrimary ? primaryBg : btnBorder;
                            button.FlatAppearance.MouseOverBackColor = isPrimary ? primaryHover : btnHover;
                            button.FlatAppearance.MouseDownBackColor = isPrimary ? primaryHover : btnHover;
                        }
                        else
                        {
                            button.BackColor = dark ? Color.FromArgb(44, 44, 44) : Color.FromArgb(241, 244, 248);
                            button.ForeColor = dark ? Color.FromArgb(128, 134, 142) : Color.FromArgb(148, 163, 184);
                            button.FlatAppearance.BorderColor = dark ? Color.FromArgb(66, 66, 66) : Color.FromArgb(218, 224, 232);
                        }
                    };
                    button.EnabledChanged += (s, a) => sync();
                    sync();
                }
                else if (child is LinkLabel)
                {
                    var link = (LinkLabel)child;
                    link.UseCompatibleTextRendering = false;
                    link.BackColor = Color.Transparent;
                    link.ForeColor = ink;
                    link.LinkColor = accent;
                    link.ActiveLinkColor = accent;
                    link.VisitedLinkColor = accent;
                }
                else if (child is Label)
                {
                    var label = (Label)child;
                    label.UseCompatibleTextRendering = false;
                    label.BackColor = Color.Transparent;
                    label.ForeColor = ReferenceEquals(label, mutedLabel) ? muted : ink;
                }
                else if (child is CheckBox)
                {
                    var check = (CheckBox)child;
                    check.UseCompatibleTextRendering = false;
                    check.BackColor = Color.Transparent;
                    check.ForeColor = ink;
                }
                else if (child is TextBoxBase)
                {
                    var box = (TextBoxBase)child;
                    box.BackColor = surface;
                    box.ForeColor = ink;
                    box.BorderStyle = BorderStyle.FixedSingle;
                    if (dark) ApplyDarkScrollbar(box);
                }
                else if (child is TableLayoutPanel || child is FlowLayoutPanel)
                {
                    child.BackColor = Color.Transparent;
                    child.ForeColor = ink;
                }

                if (child.HasChildren)
                    ApplyTree(child, primaryButton, mutedLabel, dark, canvas, surface, ink, muted, accent, primaryBg, primaryHover, btnBg, btnHover, btnBorder);
            }
        }

        private static void ApplyTitleBar(Form form, bool dark)
        {
            if (form == null || form.IsDisposed || !form.IsHandleCreated) return;
            var enabled = dark ? 1 : 0;
            try
            {
                if (DwmSetWindowAttribute(form.Handle, DwmwaUseImmersiveDarkMode, ref enabled, Marshal.SizeOf(typeof(int))) != 0)
                    DwmSetWindowAttribute(form.Handle, DwmwaUseImmersiveDarkModeBefore20H1, ref enabled, Marshal.SizeOf(typeof(int)));
            }
            catch (Exception) { }
        }

        private static void ApplyDarkScrollbar(Control control)
        {
            Action apply = () =>
            {
                if (!control.IsDisposed && control.IsHandleCreated)
                    try { SetWindowTheme(control.Handle, "DarkMode_Explorer", null); } catch (Exception) { }
            };
            control.HandleCreated += (s, a) => apply();
            apply();
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);
    }
    internal sealed class PackageFile
    {
        public string Path { get; set; }
        public string Sha256 { get; set; }
        public string Resource { get; set; }
    }

    internal sealed class PackageManifest
    {
        public string Version { get; set; }
        public List<PackageFile> Files { get; set; }
    }

    internal sealed class ScriptResult
    {
        public int Code;
        public string Output;
    }

    internal sealed class Payload : IDisposable
    {
        public string Root;
        public PackageManifest Manifest;

        public static string Hash(string path)
        {
            using (var algorithm = SHA256.Create())
            using (var input = File.OpenRead(path))
                return BitConverter.ToString(algorithm.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }

        public static Payload Extract()
        {
            var result = new Payload { Root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "WordGit-Setup-" + Guid.NewGuid().ToString("N")) };
            Directory.CreateDirectory(result.Root);
            try
            {
                var assembly = Assembly.GetExecutingAssembly();
                string json;
                using (var stream = assembly.GetManifestResourceStream("WordGit.Manifest"))
                using (var reader = new StreamReader(stream, Encoding.UTF8)) json = reader.ReadToEnd();
                result.Manifest = new JavaScriptSerializer().Deserialize<PackageManifest>(json);
                var prefix = System.IO.Path.GetFullPath(result.Root) + System.IO.Path.DirectorySeparatorChar;
                if (result.Manifest.Files == null || result.Manifest.Files.Count == 0) throw new InvalidDataException("安装清单为空。");
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in result.Manifest.Files)
                {
                    if (String.IsNullOrWhiteSpace(file.Path) || System.IO.Path.IsPathRooted(file.Path) || !names.Add(file.Path))
                        throw new InvalidDataException("安装清单包含无效或重复路径。");
                    var target = System.IO.Path.GetFullPath(System.IO.Path.Combine(result.Root, file.Path));
                    if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("安装文件路径超出临时目录。");
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target));
                    using (var input = assembly.GetManifestResourceStream(file.Resource))
                    {
                        if (input == null) throw new InvalidDataException("安装文件缺失：" + file.Path);
                        using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write)) input.CopyTo(output);
                    }
                    if (!String.Equals(Hash(target), file.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("文件校验失败：" + file.Path);
                }
                if (!names.Contains(InstallDisclaimer.DocumentPath)) throw new InvalidDataException("安装免责声明缺失。");
                File.WriteAllText(System.IO.Path.Combine(result.Root, "manifest.json"), json, new UTF8Encoding(true));
                var identity = AssemblyName.GetAssemblyName(System.IO.Path.Combine(result.Root, "bin", "WordGit.dll"));
                if (identity.Name != "WordGit" || identity.Version.ToString() != result.Manifest.Version) throw new InvalidDataException("安装包版本不一致。");
                var script = File.ReadAllBytes(System.IO.Path.Combine(result.Root, "install.ps1"));
                if (script.Length < 3 || script[0] != 239 || script[1] != 187 || script[2] != 191)
                    throw new InvalidDataException("安装脚本编码不兼容 Windows PowerShell。");
                return result;
            }
            catch { result.Dispose(); throw; }
        }

        public ScriptResult Run(string mode, string dataDirectory = null, string gitArchive = null, Action<string> onLine = null)
        {
            var executable = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
            var script = System.IO.Path.Combine(Root, "install.ps1");
            var arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + Quote(script);
            if (!String.IsNullOrEmpty(mode)) arguments += " " + mode;
            if (!String.IsNullOrEmpty(dataDirectory)) arguments += " -DataDirectory " + Quote(dataDirectory);
            if (!String.IsNullOrEmpty(gitArchive)) arguments += " -GitArchive " + Quote(gitArchive);
            arguments += " -SetupExecutable " + Quote(Assembly.GetExecutingAssembly().Location);
            var start = new ProcessStartInfo(executable, arguments) {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Root
            };
            // Started from a PowerShell 7 terminal, Setup inherits a module path whose 7.x modules
            // Windows PowerShell 5.1 cannot load; without it, 5.1 uses its own defaults.
            start.EnvironmentVariables.Remove("PSModulePath");
            using (var process = new Process { StartInfo = start })
            {
                // Lines are reported as they arrive, so a Git download shows its progress.
                var output = new StringBuilder();
                var error = new StringBuilder();
                process.OutputDataReceived += (sender, args) =>
                {
                    if (args.Data == null) return;
                    lock (output) output.AppendLine(args.Data);
                    if (onLine != null) onLine(args.Data);
                };
                process.ErrorDataReceived += (sender, args) =>
                {
                    if (args.Data == null) return;
                    lock (output) error.AppendLine(args.Data);
                    if (onLine != null) onLine(args.Data);
                };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                // Without a timeout, WaitForExit also waits for both streams to reach their end.
                process.WaitForExit();
                lock (output) return new ScriptResult { Code = process.ExitCode, Output = output.ToString() + error.ToString() };
            }
        }

        internal static string Quote(string value)
        {
            var output = new StringBuilder("\"");
            var slashes = 0;
            foreach (var character in value)
            {
                if (character == '\\') { slashes++; continue; }
                if (character == '"') { output.Append('\\', slashes * 2 + 1); output.Append(character); slashes = 0; continue; }
                output.Append('\\', slashes); slashes = 0; output.Append(character);
            }
            output.Append('\\', slashes * 2);
            return output.Append('"').ToString();
        }

        public void Dispose()
        {
            if (String.IsNullOrEmpty(Root)) return;
            var target = System.IO.Path.GetFullPath(Root);
            var parent = System.IO.Path.GetFullPath(System.IO.Path.GetTempPath()).TrimEnd('\\') + "\\";
            if (target.StartsWith(parent, StringComparison.OrdinalIgnoreCase) && System.IO.Path.GetFileName(target).StartsWith("WordGit-Setup-", StringComparison.Ordinal))
                try { Directory.Delete(target, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    internal sealed class SetupForm : Form
    {
        private readonly Payload payload;
        private readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
        private readonly Button install = new Button { Text = "安装 / 更新", AutoSize = true };
        private readonly Button uninstall = new Button { Text = "卸载", AutoSize = true };
        private readonly Button check = new Button { Text = "检查环境", AutoSize = true };
        private readonly Button close = new Button { Text = "关闭", AutoSize = true };
        private readonly Button browse = new Button { Text = "浏览…", AutoSize = true };
        private readonly TextBox dataDirectory = new TextBox { Dock = DockStyle.Fill, AccessibleName = "数据目录" };
        private readonly ProgressBar progress = new ProgressBar { Dock = DockStyle.Fill, Height = 14, Visible = false, Style = ProgressBarStyle.Marquee };
        private bool busy, waitingForEditors, removed;
        private CancellationTokenSource waitCancel;
        private string gitArchive;

        public SetupForm(Payload payload, bool uninstallMode, bool checkEnvironment = true)
        {
            this.payload = payload;
            Text = "WordGit 安装与维护";
            Font = SetupTheme.CreateUiFont();
            AutoScaleMode = AutoScaleMode.Font;
            try
            {
                var appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (appIcon != null) Icon = appIcon;
            }
            catch (Exception) { }
            ClientSize = new Size(610, 420);
            MinimumSize = new Size(560, 400);
            StartPosition = FormStartPosition.CenterScreen;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(18) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);
            layout.Controls.Add(new Label { Text = "WordGit " + new Version(payload.Manifest.Version).ToString(3), Font = new Font(Font.FontFamily, 20, FontStyle.Bold), AutoSize = true }, 0, 0);
            layout.Controls.Add(new Label { Text = "适用于 Microsoft Word 和 WPS 文字。\r\n安装、更新或卸载前，请保存并关闭编辑器。", AutoSize = true, Margin = new Padding(0, 10, 0, 10) }, 0, 1);
            var links = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10) };
            // Git is downloaded during installation when the computer has no Git 2.46+; offline
            // machines can point to a MinGit ZIP fetched elsewhere.
            var offlineGit = new LinkLabel { Text = "离线安装 Git（选择 MinGit 压缩包）…", AutoSize = true, Margin = new Padding(0, 0, 16, 0), Visible = !uninstallMode };
            offlineGit.LinkClicked += (sender, args) => ChooseGitArchive(offlineGit);
            links.Controls.Add(offlineGit);
            AddLink(links, "下载 .NET Framework 4.8", "https://dotnet.microsoft.com/download/dotnet-framework/net48");
            layout.Controls.Add(links, 0, 2);
            var current = CurrentDataDirectory();
            dataDirectory.Text = current;
            var location = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3,
                Margin = new Padding(0, 0, 0, 10), Visible = !uninstallMode };
            location.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            location.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var locationLabel = new Label { Text = "数据目录", AutoSize = true };
            var locationHint = new Label { Text = "更改位置会迁移已有提交历史。", AutoSize = true };
            location.Controls.Add(locationLabel, 0, 0);
            location.Controls.Add(dataDirectory, 0, 1);
            location.Controls.Add(browse, 1, 1);
            location.Controls.Add(locationHint, 0, 2);
            location.SetColumnSpan(locationHint, 2);
            layout.Controls.Add(location, 0, 3);
            log.Text = uninstallMode ? "点击“卸载”移除插件，版本历史和审阅稿会保留。" : "正在检查运行环境和安装文件……";
            layout.Controls.Add(log, 0, 4);
            layout.Controls.Add(progress, 0, 5);
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0), WrapContents = true };
            foreach (var button in new[] { install, uninstall, check, close }) { button.Padding = new Padding(8, 3, 8, 3); buttons.Controls.Add(button); }
            layout.Controls.Add(buttons, 0, 6);
            install.Click += (sender, args) =>
            {
                var selected = dataDirectory.Text.Trim();
                if (!uninstallMode && selected.Length == 0) { dataDirectory.Focus(); return; }
                using (var disclaimer = new InstallDisclaimer(payload.Root))
                {
                    if (disclaimer.ShowDialog(this) != DialogResult.OK)
                    {
                        Close();
                        return;
                    }
                }
                Run("", uninstallMode || String.Equals(CurrentDataDirectory(), selected, StringComparison.OrdinalIgnoreCase) ? null : selected);
            };
            browse.Click += (sender, args) => BrowseDataDirectory();
            uninstall.Click += (sender, args) => Run("-Uninstall");
            check.Click += (sender, args) => Run("-CheckOnly");
            close.Click += (sender, args) =>
            {
                if (waitingForEditors && waitCancel != null)
                {
                    waitCancel.Cancel();
                    return;
                }
                Close();
            };
            FormClosing += (sender, args) =>
            {
                if (waitingForEditors && waitCancel != null)
                {
                    waitCancel.Cancel();
                    return;
                }
                if (busy) args.Cancel = true;
            };
            FormClosed += (sender, args) =>
            {
                if (waitCancel != null) { waitCancel.Cancel(); waitCancel.Dispose(); waitCancel = null; }
                if (removed) Program.ScheduleCleanup();
            };
            SetupTheme.Apply(this, uninstallMode ? uninstall : install, locationHint);
            Load += (sender, args) => FitToContent(layout);
            if (!uninstallMode && checkEnvironment) Shown += (sender, args) => Run("-CheckOnly");
        }

        // The design size (610 x 420) is in pixels at 100 %; with larger text or display scaling the
        // fixed rows grow and squeeze the log. Scale the width with the font, then make the height
        // fit every fixed row plus about nine log lines, within the screen's working area.
        private void FitToContent(TableLayoutPanel layout)
        {
            var screen = Screen.FromControl(this).WorkingArea;
            var scale = Math.Max(1.0, Font.Height / 15.0);
            var chromeWidth = Width - ClientSize.Width;
            var chromeHeight = Height - ClientSize.Height;
            var width = Math.Min(screen.Width * 9 / 10 - chromeWidth, (int)Math.Round(610 * scale));
            if (ClientSize.Width < width) ClientSize = new Size(width, ClientSize.Height);
            layout.PerformLayout();
            var rows = layout.GetRowHeights();
            var fixedHeight = layout.Padding.Vertical;
            for (var row = 0; row < rows.Length; row++) if (row != 4) fixedHeight += rows[row];
            // The progress bar stays hidden until an operation runs; keep its room reserved.
            if (!progress.Visible) fixedHeight += progress.Height + progress.Margin.Vertical;
            var lineHeight = log.Font.Height;
            var maxClient = screen.Height * 9 / 10 - chromeHeight;
            var target = Math.Min(maxClient, fixedHeight + lineHeight * 9 + 10);
            if (ClientSize.Height < target) ClientSize = new Size(ClientSize.Width, target);
            MinimumSize = new Size(Math.Min(width, (int)Math.Round(560 * scale)) + chromeWidth,
                Math.Min(maxClient, fixedHeight + lineHeight * 4 + 10) + chromeHeight);
            if (StartPosition == FormStartPosition.CenterScreen)
                Location = new Point(screen.Left + Math.Max(0, (screen.Width - Width) / 2), screen.Top + Math.Max(0, (screen.Height - Height) / 2));
        }

        private static string CurrentDataDirectory()
        {
            var root = Environment.GetEnvironmentVariable("WORDGIT_HOME");
            if (String.IsNullOrEmpty(root))
                root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WordGit");
            try
            {
                var config = Path.Combine(root, "data-directory.json");
                if (File.Exists(config))
                {
                    var values = new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(File.ReadAllText(config));
                    string directory;
                    if (values != null && values.TryGetValue("directory", out directory) && !String.IsNullOrEmpty(directory))
                        return directory;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            return root;
        }

        private void BrowseDataDirectory()
        {
            using (var picker = new FolderBrowserDialog { Description = "选择 WordGit 数据目录", SelectedPath = dataDirectory.Text })
                if (picker.ShowDialog(this) == DialogResult.OK) dataDirectory.Text = picker.SelectedPath;
        }

        private void ChooseGitArchive(LinkLabel link)
        {
            using (var picker = new OpenFileDialog { Title = "选择 MinGit 压缩包（MinGit-*-64-bit.zip）", Filter = "MinGit 压缩包 (MinGit-*.zip)|MinGit-*.zip|ZIP 文件 (*.zip)|*.zip", CheckFileExists = true })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                gitArchive = picker.FileName;
                link.Text = "离线 Git：" + Path.GetFileName(gitArchive) + "（点击更换）";
                log.Text = "安装时将从所选压缩包安装 Git，并校验 SHA-256；文件不对时会提示正确的下载地址。";
            }
        }

        private static void AddLink(FlowLayoutPanel parent, string title, string url)
        {
            var link = new LinkLabel { Text = title, AutoSize = true, Margin = new Padding(0, 0, 16, 0) };
            link.LinkClicked += (sender, args) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            parent.Controls.Add(link);
        }

        private static string[] RunningEditorNames()
        {
            var running = new List<string>();
            try
            {
                if (Process.GetProcessesByName("WINWORD").Length > 0)
                    running.Add("Microsoft Word");
            }
            catch (Exception) { }
            try
            {
                if (Process.GetProcessesByName("wps").Any(p => p.MainWindowHandle != IntPtr.Zero))
                    running.Add("WPS 文字");
            }
            catch (Exception) { }
            return running.ToArray();
        }

        private async void Run(string mode, string selectedDirectory = null)
        {
            if (busy) return;
            busy = true;
            foreach (var button in new[] { install, uninstall, check, close }) button.Enabled = false;
            browse.Enabled = dataDirectory.Enabled = false;
            progress.Visible = true;
            try
            {
                if (mode == "" || mode == "-Uninstall")
                {
                    var editors = RunningEditorNames();
                    if (editors.Length > 0)
                    {
                        waitingForEditors = true;
                        if (waitCancel != null) waitCancel.Dispose();
                        waitCancel = new CancellationTokenSource();
                        close.Text = "取消等待";
                        close.Enabled = true;
                        var actionName = mode == "-Uninstall" ? "卸载" : "安装";
                        while (editors.Length > 0)
                        {
                            log.Text = "检测到以下编辑器正在运行：" + String.Join("、", editors) +
                                "。\r\n请先保存文档并关闭所有窗口，关闭后将自动继续" + actionName + "……";
                            await Task.Delay(750, waitCancel.Token);
                            editors = RunningEditorNames();
                        }
                        waitingForEditors = false;
                        close.Text = "关闭";
                        close.Enabled = false;
                    }
                }
                log.Text = mode == "-Uninstall" ? "正在卸载插件，保留版本历史……" : mode == "-CheckOnly" ? "正在检查运行环境……" : "正在安装 WordGit……";
                var archive = mode == "" ? gitArchive : null;
                Action<string> append = line =>
                {
                    if (IsDisposed) return;
                    try { BeginInvoke(new Action(() => { if (!IsDisposed) log.AppendText("\r\n" + line); })); }
                    catch (InvalidOperationException) { }
                };
                var result = await Task.Run(() => payload.Run(mode, selectedDirectory, archive, append));
                removed = result.Code == 0 && mode == "-Uninstall" || removed && mode == "-CheckOnly";
                log.Text = result.Output.Trim();
                if (result.Code != 0) log.AppendText("\r\n\r\n操作未完成。请根据上面的提示处理后重试。");
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed) log.Text = "已取消等待。保存并关闭编辑器后可随时重试。";
            }
            catch (Exception error) { if (!IsDisposed) log.Text = "操作未完成：" + error.Message; }
            finally
            {
                waitingForEditors = false;
                busy = false;
                if (!IsDisposed)
                {
                    progress.Visible = false;
                    close.Text = "关闭";
                    foreach (var button in new[] { install, uninstall, check, close }) button.Enabled = true;
                    browse.Enabled = dataDirectory.Enabled = true;
                }
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "/cleanup") return CleanupInstalledCopy(Int32.Parse(args[1]));
            try
            {
                using (var payload = Payload.Extract())
                {
                    if (args.Length == 1 && args[0] == "/verify") { Console.WriteLine("PASS: embedded payload, SHA-256, version and script encoding."); return 0; }
                    if (args.Length == 1 && (args[0] == "/check" || args[0] == "/plan"))
                    {
                        var result = payload.Run(args[0] == "/plan" ? "-Plan" : "-CheckOnly");
                        Console.Write(result.Output);
                        return result.Code;
                    }
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.Run(new SetupForm(payload, args.Length == 1 && args[0] == "/uninstall"));
                }
                return 0;
            }
            catch (Exception error)
            {
                if (args.Length > 0) Console.Error.WriteLine(error.Message);
                else MessageBox.Show(error.Message, "WordGit 安装未完成", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        internal static void ScheduleCleanup()
        {
            try
            {
                var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "WordGit-Setup-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                var copy = System.IO.Path.Combine(folder, "cleanup.exe");
                File.Copy(Assembly.GetExecutingAssembly().Location, copy);
                Process.Start(new ProcessStartInfo(copy, "/cleanup " + Process.GetCurrentProcess().Id) {
                    UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
                });
            }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private static int CleanupInstalledCopy(int parentId)
        {
            try
            {
                try { using (var parent = Process.GetProcessById(parentId)) if (!parent.WaitForExit(30000)) return 1; }
                catch (ArgumentException) { }
                using (var registered = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\WordGit"))
                    if (registered != null) return 0;
                var parentFolder = System.IO.Path.GetFullPath(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WordGit"));
                var folder = System.IO.Path.GetFullPath(System.IO.Path.Combine(parentFolder, "app"));
                if (!folder.StartsWith(parentFolder + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return 1;
                var executable = System.IO.Path.Combine(folder, "WordGit.Setup.exe");
                if (File.Exists(executable) && Payload.Hash(executable) == Payload.Hash(Assembly.GetExecutingAssembly().Location)) File.Delete(executable);
                if (Directory.Exists(folder) && Directory.GetFileSystemEntries(folder).Length == 0) Directory.Delete(folder, false);
                return 0;
            }
            catch (IOException) { return 1; } catch (UnauthorizedAccessException) { return 1; }
        }
    }
}
