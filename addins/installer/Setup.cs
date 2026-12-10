using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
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

        internal static void Apply(Form form, Button primaryButton, params Label[] mutedLabels)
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

            var mutedSet = new HashSet<Label>(mutedLabels == null ? new Label[0] : mutedLabels.Where(item => item != null));
            ApplyTree(form, primaryButton, mutedSet, dark, canvas, surface, ink, muted, accent, primaryBg, primaryHover, btnBg, btnHover, btnBorder);
        }

        private static void ApplyTree(Control parent, Button primaryButton, HashSet<Label> mutedLabels, bool dark,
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
                    label.ForeColor = mutedLabels.Contains(label) ? muted : ink;
                }
                else if (child is CheckBox)
                {
                    var check = (CheckBox)child;
                    check.UseCompatibleTextRendering = false;
                    check.BackColor = Color.Transparent;
                    check.ForeColor = ink;
                }
                else if (child is SetupComboBox)
                {
                    ((SetupComboBox)child).ApplyTheme(dark, surface, btnBg, btnBorder, ink);
                }
                else if (child is ComboBox)
                {
                    var combo = (ComboBox)child;
                    combo.BackColor = surface;
                    combo.ForeColor = ink;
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
                    ApplyTree(child, primaryButton, mutedLabels, dark, canvas, surface, ink, muted, accent, primaryBg, primaryHover, btnBg, btnHover, btnBorder);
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

    internal sealed class SetupComboBox : ComboBox
    {
        private const int WM_PAINT = 0x000F;
        private const int WM_PRINT = 0x0317;
        private const int WM_PRINTCLIENT = 0x0318;
        private bool dark;
        private Color bg = Color.White, border = Color.Gray, fg = Color.Black;

        internal void ApplyTheme(bool isDark, Color surface, Color buttonBg, Color buttonBorder, Color ink)
        {
            dark = isDark;
            bg = isDark ? buttonBg : surface;
            border = buttonBorder;
            fg = ink;
            BackColor = isDark ? surface : Color.White;
            ForeColor = ink;
            Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (!dark) return;
            if (m.Msg == WM_PAINT)
            {
                using (var graphics = Graphics.FromHwnd(Handle))
                    PaintDarkSurface(graphics);
            }
            else if ((m.Msg == WM_PRINT || m.Msg == WM_PRINTCLIENT) && m.WParam != IntPtr.Zero)
            {
                try
                {
                    using (var graphics = Graphics.FromHdc(m.WParam))
                        PaintDarkSurface(graphics);
                }
                catch (Exception) { }
            }
        }

        private void PaintDarkSurface(Graphics graphics)
        {
            var fillBg = Enabled ? bg : Color.FromArgb(44, 44, 44);
            var frame = Enabled ? border : Color.FromArgb(66, 66, 66);
            var textFg = Enabled ? fg : Color.FromArgb(128, 134, 142);
            using (var fill = new SolidBrush(fillBg))
                graphics.FillRectangle(fill, 0, 0, Width, Height);
            using (var pen = new Pen(frame))
                graphics.DrawRectangle(pen, 0, 0, Math.Max(0, Width - 1), Math.Max(0, Height - 1));
            var arrowWidth = SystemInformation.VerticalScrollBarWidth;
            var textRect = new Rectangle(6, 0, Math.Max(0, Width - arrowWidth - 8), Height);
            var text = SelectedItem == null ? "" : GetItemText(SelectedItem);
            TextRenderer.DrawText(graphics, text, Font, textRect, textFg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            var cx = Width - arrowWidth / 2f - 1f;
            var cy = Height / 2f;
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var arrowPen = new Pen(textFg, 1.4f))
                graphics.DrawLines(arrowPen, new[]
                {
                    new PointF(cx - 3.5f, cy - 1.5f),
                    new PointF(cx, cy + 2f),
                    new PointF(cx + 3.5f, cy - 1.5f)
                });
        }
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
                if (!names.Contains(InstallDisclaimer.DocumentPath) || !names.Contains(InstallDisclaimer.EnglishDocumentPath))
                    throw new InvalidDataException("安装免责声明缺失。");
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

        public ScriptResult Run(string mode, string dataDirectory = null, string gitArchive = null, Action<string> onLine = null, string language = null)
        {
            var executable = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
            var script = System.IO.Path.Combine(Root, "install.ps1");
            var arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + Quote(script);
            if (!String.IsNullOrEmpty(mode)) arguments += " " + mode;
            if (!String.IsNullOrEmpty(dataDirectory)) arguments += " -DataDirectory " + Quote(dataDirectory);
            if (!String.IsNullOrEmpty(gitArchive)) arguments += " -GitArchive " + Quote(gitArchive);
            if (!String.IsNullOrEmpty(language)) arguments += " -Language " + Quote(language);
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

        // State of the machine-wide copy of this account's COM classes: none, foreign, current or stale
        // (see -MachineRegistration in install.ps1).
        public string MachineRegistrationStatus()
        {
            var result = Run("-MachineRegistration Status");
            if (result.Code != 0) return "none";
            var lines = result.Output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            return lines.Length == 0 ? "none" : lines[lines.Length - 1].Trim();
        }

        internal static bool IsElevated()
        {
            using (var identity = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        // Register or Remove the machine-wide COM classes. Without administrator rights Setup starts an
        // elevated copy of itself (UAC prompt) that writes the script output to a file read back here.
        // A declined prompt surfaces as Win32Exception 1223.
        public ScriptResult RunMachineRegistration(string mode)
        {
            if (mode != "Register" && mode != "Remove") throw new ArgumentException("mode");
            if (IsElevated()) return Run("-MachineRegistration " + mode);
            var output = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "WordGit-Registration-" + Guid.NewGuid().ToString("N") + ".log");
            try
            {
                var start = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "/machine-registration " + mode + " " + Quote(output))
                {
                    UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var process = Process.Start(start))
                {
                    process.WaitForExit();
                    var text = File.Exists(output) ? File.ReadAllText(output, Encoding.UTF8) : "";
                    return new ScriptResult { Code = process.ExitCode, Output = text };
                }
            }
            finally { try { File.Delete(output); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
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
        private sealed class LanguageChoice
        {
            internal readonly string Code;
            internal readonly string Label;
            internal LanguageChoice(string code, string label) { Code = code; Label = label; }
            public override string ToString() { return Label; }
        }

        private readonly Payload payload;
        private readonly bool uninstallMode;
        private readonly Label subtitle = new Label { AutoSize = true, Margin = new Padding(0, 10, 0, 10) };
        private readonly Label languageLabel = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 6, 0) };
        private readonly ComboBox languagePicker = new SetupComboBox
        {
            Name = "setupLanguage",
            AccessibleName = "界面语言",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 148,
            Margin = new Padding(0, 1, 0, 0)
        };
        private readonly LinkLabel offlineGit = new LinkLabel { AutoSize = true, Margin = new Padding(0, 0, 16, 0) };
        private readonly LinkLabel dotnetLink = new LinkLabel { AutoSize = true, Margin = new Padding(0, 0, 16, 0) };
        private readonly LinkLabel repairLink = new LinkLabel { Name = "repairLink", AutoSize = true, Margin = new Padding(0, 0, 16, 0) };
        private readonly Label locationLabel = new Label { AutoSize = true };
        private readonly Label locationHint = new Label { AutoSize = true };
        private readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
        private readonly Button install = new Button { Name = "installButton", AutoSize = true };
        private readonly Button uninstall = new Button { Name = "uninstallButton", AutoSize = true };
        private readonly Button check = new Button { Name = "checkButton", AutoSize = true };
        private readonly Button close = new Button { Name = "closeButton", AutoSize = true };
        private readonly Button browse = new Button { Name = "browseButton", AutoSize = true };
        private readonly TextBox dataDirectory = new TextBox { Name = "dataDirectory", Dock = DockStyle.Fill, AccessibleName = "数据目录" };
        private readonly ProgressBar progress = new ProgressBar { Dock = DockStyle.Fill, Height = 14, Visible = false, Style = ProgressBarStyle.Marquee };
        private bool busy, waitingForEditors, removed, logIsInitialStatus;
        private CancellationTokenSource waitCancel;
        private string gitArchive;

        public SetupForm(Payload payload, bool uninstallMode, bool checkEnvironment = true, string initialLanguage = null)
        {
            this.payload = payload;
            this.uninstallMode = uninstallMode;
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

            // Header row: WordGit version on the left, live language selector on the right.
            var header = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            header.Controls.Add(new Label
            {
                Text = "WordGit " + new Version(payload.Manifest.Version).ToString(3),
                Font = new Font(Font.FontFamily, 20, FontStyle.Bold),
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0)
            }, 0, 0);

            var langRow = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false,
                Anchor = AnchorStyles.Right,
                Margin = new Padding(8, 6, 0, 0)
            };
            languagePicker.Items.Add(new LanguageChoice("auto", "跟随系统 / Auto"));
            languagePicker.Items.Add(new LanguageChoice("zh-CN", "简体中文"));
            languagePicker.Items.Add(new LanguageChoice("en", "English"));
            var initial = String.IsNullOrEmpty(initialLanguage) ? CurrentLanguageSetting() : initialLanguage;
            languagePicker.SelectedIndex = IndexOfLanguage(initial);
            languagePicker.SelectedIndexChanged += (sender, args) => ApplyLanguage();
            langRow.Controls.Add(languageLabel);
            langRow.Controls.Add(languagePicker);
            header.Controls.Add(langRow, 1, 0);
            layout.Controls.Add(header, 0, 0);

            layout.Controls.Add(subtitle, 0, 1);

            var links = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10) };
            // Git is downloaded during installation when the computer has no Git 2.46+; offline
            // machines can point to a MinGit ZIP fetched elsewhere.
            offlineGit.Visible = !uninstallMode;
            offlineGit.LinkClicked += (sender, args) => ChooseGitArchive();
            links.Controls.Add(offlineGit);
            dotnetLink.LinkClicked += (sender, args) => Process.Start(new ProcessStartInfo("https://dotnet.microsoft.com/download/dotnet-framework/net48") { UseShellExecute = true });
            links.Controls.Add(dotnetLink);
            // For computers where Word ignores per-user COM classes and unticks WordGit (issue #6).
            repairLink.LinkClicked += (sender, args) => RepairWordLoading();
            links.Controls.Add(repairLink);
            layout.Controls.Add(links, 0, 2);

            var current = CurrentDataDirectory();
            dataDirectory.Text = current;
            var location = new TableLayoutPanel
            {
                AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3,
                Margin = new Padding(0, 0, 0, 10), Visible = !uninstallMode
            };
            location.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            location.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            location.Controls.Add(locationLabel, 0, 0);
            location.Controls.Add(dataDirectory, 0, 1);
            location.Controls.Add(browse, 1, 1);
            location.Controls.Add(locationHint, 0, 2);
            location.SetColumnSpan(locationHint, 2);
            layout.Controls.Add(location, 0, 3);

            logIsInitialStatus = true;
            layout.Controls.Add(log, 0, 4);
            layout.Controls.Add(progress, 0, 5);
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0), WrapContents = true };
            foreach (var button in new[] { install, uninstall, check, close }) { button.Padding = new Padding(8, 3, 8, 3); buttons.Controls.Add(button); }
            layout.Controls.Add(buttons, 0, 6);

            install.Click += (sender, args) =>
            {
                var selected = dataDirectory.Text.Trim();
                if (!uninstallMode && selected.Length == 0) { dataDirectory.Focus(); return; }
                using (var disclaimer = new InstallDisclaimer(payload.Root, IsEnglish))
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

            ApplyLanguage();
            SetupTheme.Apply(this, uninstallMode ? uninstall : install, locationHint, languageLabel);
            Load += (sender, args) => FitToContent(layout);
            if (!uninstallMode && checkEnvironment) Shown += (sender, args) => Run("-CheckOnly");
        }

        internal string SelectedLanguageCode
        {
            get
            {
                var choice = languagePicker.SelectedItem as LanguageChoice;
                return choice == null ? "auto" : choice.Code;
            }
        }

        internal bool IsEnglish
        {
            get
            {
                var code = SelectedLanguageCode;
                if (String.Equals(code, "en", StringComparison.OrdinalIgnoreCase)) return true;
                if (String.Equals(code, "zh-CN", StringComparison.OrdinalIgnoreCase)) return false;
                return !CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            }
        }

        private int IndexOfLanguage(string code)
        {
            for (var i = 0; i < languagePicker.Items.Count; i++)
            {
                var choice = languagePicker.Items[i] as LanguageChoice;
                if (choice != null && String.Equals(choice.Code, code, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return 0;
        }

        private void ApplyLanguage()
        {
            var en = IsEnglish;
            Text = en ? "WordGit Setup & Maintenance" : "WordGit 安装与维护";
            languageLabel.Text = en ? "Language" : "语言";
            subtitle.Text = en
                ? "For Microsoft Word and WPS Writer.\r\nSave and close your editors before installing, updating, or uninstalling."
                : "适用于 Microsoft Word 和 WPS 文字。\r\n安装、更新或卸载前，请保存并关闭编辑器。";
            offlineGit.Text = String.IsNullOrEmpty(gitArchive)
                ? (en ? "Install Git offline (choose MinGit archive)…" : "离线安装 Git（选择 MinGit 压缩包）…")
                : (en ? "Offline Git: " + Path.GetFileName(gitArchive) + " (click to change)" : "离线 Git：" + Path.GetFileName(gitArchive) + "（点击更换）");
            dotnetLink.Text = en ? "Download .NET Framework 4.8" : "下载 .NET Framework 4.8";
            repairLink.Text = en ? "Word can't load WordGit? Repair (admin)" : "Word 无法加载 WordGit？修复（需管理员）";
            locationLabel.Text = en ? "Data directory" : "数据目录";
            locationHint.Text = en ? "Changing this location migrates existing commit history." : "更改位置会迁移已有提交历史。";
            browse.Text = en ? "Browse…" : "浏览…";
            install.Text = en ? "Install / Update" : "安装 / 更新";
            uninstall.Text = en ? "Uninstall" : "卸载";
            check.Text = en ? "Check" : "检查环境";
            close.Text = waitingForEditors ? (en ? "Cancel wait" : "取消等待") : (en ? "Close" : "关闭");
            if (logIsInitialStatus && !busy)
            {
                log.Text = uninstallMode
                    ? (en ? "Click \"Uninstall\" to remove the add-in. Your version history and review drafts are preserved." : "点击“卸载”移除插件，版本历史和审阅稿会保留。")
                    : (en ? "Checking environment and installation package…" : "正在检查运行环境和安装文件……");
            }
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

        private static string WordGitHome()
        {
            var root = Environment.GetEnvironmentVariable("WORDGIT_HOME");
            if (String.IsNullOrEmpty(root))
                root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WordGit");
            return root;
        }

        private static string CurrentLanguageSetting()
        {
            try
            {
                var file = Path.Combine(WordGitHome(), "settings.json");
                if (!File.Exists(file)) return "auto";
                var values = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(file)) as Dictionary<string, object>;
                object lang;
                if (values != null && values.TryGetValue("language", out lang) && lang is string && !String.IsNullOrWhiteSpace((string)lang))
                    return ((string)lang).Trim();
            }
            catch (Exception) { }
            return "auto";
        }

        private static string CurrentDataDirectory()
        {
            var root = WordGitHome();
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
            using (var picker = new FolderBrowserDialog
            {
                Description = IsEnglish ? "Select WordGit data directory" : "选择 WordGit 数据目录",
                SelectedPath = dataDirectory.Text
            })
                if (picker.ShowDialog(this) == DialogResult.OK) dataDirectory.Text = picker.SelectedPath;
        }

        private void ChooseGitArchive()
        {
            var en = IsEnglish;
            using (var picker = new OpenFileDialog
            {
                Title = en ? "Select MinGit archive (MinGit-*-64-bit.zip)" : "选择 MinGit 压缩包（MinGit-*-64-bit.zip）",
                Filter = en ? "MinGit archive (MinGit-*.zip)|MinGit-*.zip|ZIP files (*.zip)|*.zip" : "MinGit 压缩包 (MinGit-*.zip)|MinGit-*.zip|ZIP 文件 (*.zip)|*.zip",
                CheckFileExists = true
            })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                gitArchive = picker.FileName;
                logIsInitialStatus = false;
                ApplyLanguage();
                log.Text = en
                    ? "Git will be installed from the selected archive with SHA-256 verification."
                    : "安装时将从所选压缩包安装 Git，并校验 SHA-256；文件不对时会提示正确的下载地址。";
            }
        }

        private static string[] RunningEditorNames(bool english)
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
                    running.Add(english ? "WPS Writer" : "WPS 文字");
            }
            catch (Exception) { }
            return running.ToArray();
        }

        private async void Run(string mode, string selectedDirectory = null)
        {
            if (busy) return;
            busy = true;
            logIsInitialStatus = false;
            var en = IsEnglish;
            var chosenLanguage = SelectedLanguageCode;
            foreach (var button in new[] { install, uninstall, check, close }) button.Enabled = false;
            browse.Enabled = dataDirectory.Enabled = languagePicker.Enabled = repairLink.Enabled = false;
            progress.Visible = true;
            try
            {
                if (mode == "" || mode == "-Uninstall")
                {
                    var editors = RunningEditorNames(en);
                    if (editors.Length > 0)
                    {
                        waitingForEditors = true;
                        if (waitCancel != null) waitCancel.Dispose();
                        waitCancel = new CancellationTokenSource();
                        close.Text = en ? "Cancel wait" : "取消等待";
                        close.Enabled = true;
                        while (editors.Length > 0)
                        {
                            if (en)
                            {
                                var verb = mode == "-Uninstall" ? "uninstallation" : "installation";
                                log.Text = "Running editor(s) detected: " + String.Join(", ", editors) +
                                    ".\r\nSave your documents and close all windows; " + verb + " will continue automatically…";
                            }
                            else
                            {
                                var actionName = mode == "-Uninstall" ? "卸载" : "安装";
                                log.Text = "检测到以下编辑器正在运行：" + String.Join("、", editors) +
                                    "。\r\n请先保存文档并关闭所有窗口，关闭后将自动继续" + actionName + "……";
                            }
                            await Task.Delay(750, waitCancel.Token);
                            editors = RunningEditorNames(en);
                        }
                        waitingForEditors = false;
                        close.Text = en ? "Close" : "关闭";
                        close.Enabled = false;
                    }
                }
                log.Text = mode == "-Uninstall"
                    ? (en ? "Uninstalling add-in while preserving version history…" : "正在卸载插件，保留版本历史……")
                    : mode == "-CheckOnly"
                        ? (en ? "Checking environment…" : "正在检查运行环境……")
                        : (en ? "Installing WordGit…" : "正在安装 WordGit……");
                var archive = mode == "" ? gitArchive : null;
                var languageArg = mode == "-Uninstall" ? null : chosenLanguage;
                Action<string> append = line =>
                {
                    if (IsDisposed) return;
                    try { BeginInvoke(new Action(() => { if (!IsDisposed) log.AppendText("\r\n" + line); })); }
                    catch (InvalidOperationException) { }
                };
                var result = await Task.Run(() => payload.Run(mode, selectedDirectory, archive, append, languageArg));
                removed = result.Code == 0 && mode == "-Uninstall" || removed && mode == "-CheckOnly";
                log.Text = result.Output.Trim();
                if (result.Code != 0)
                    log.AppendText(en ? "\r\n\r\nOperation did not complete. Review the details above and try again." : "\r\n\r\n操作未完成。请根据上面的提示处理后重试。");
                else if (mode == "" || mode == "-Uninstall")
                    await OfferMachineRegistrationUpdate(mode == "-Uninstall", en);
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed)
                    log.Text = en ? "Waiting cancelled. Save and close your editors, then try again." : "已取消等待。保存并关闭编辑器后可随时重试。";
            }
            catch (Exception error)
            {
                if (!IsDisposed) log.Text = (en ? "Operation failed: " : "操作未完成：") + error.Message;
            }
            finally
            {
                waitingForEditors = false;
                busy = false;
                if (!IsDisposed)
                {
                    progress.Visible = false;
                    ApplyLanguage();
                    foreach (var button in new[] { install, uninstall, check, close }) button.Enabled = true;
                    browse.Enabled = dataDirectory.Enabled = languagePicker.Enabled = repairLink.Enabled = true;
                }
            }
        }

        // After installing or uninstalling, a machine-wide copy (from "Repair", or added by hand) may point
        // to the previous DLL or to a removed install; offer to update or remove it with UAC.
        private async Task OfferMachineRegistrationUpdate(bool uninstalling, bool en)
        {
            var status = await Task.Run(() => payload.MachineRegistrationStatus());
            if (status != "stale" || IsDisposed) return;
            var question = uninstalling
                ? (en ? "WordGit components registered for all accounts on this computer are still present. Remove them now? Windows will ask for administrator permission."
                      : "本机仍保留着为所有账户注册的 WordGit 组件。现在移除吗？Windows 会请求管理员授权。")
                : (en ? "WordGit components registered for all accounts on this computer still point to the previous version. Update them now? Windows will ask for administrator permission."
                      : "为本机所有账户注册的 WordGit 组件仍指向旧版本。现在更新吗？Windows 会请求管理员授权。");
            if (MessageBox.Show(this, question, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            var text = await MachineRegistrationText(uninstalling ? "Remove" : "Register", en);
            if (!IsDisposed) log.AppendText("\r\n\r\n" + text);
        }

        private async void RepairWordLoading()
        {
            if (busy) return;
            busy = true;
            logIsInitialStatus = false;
            var en = IsEnglish;
            foreach (var button in new[] { install, uninstall, check, close }) button.Enabled = false;
            browse.Enabled = dataDirectory.Enabled = languagePicker.Enabled = repairLink.Enabled = false;
            progress.Visible = true;
            log.Text = en ? "Registering WordGit for all accounts on this computer…" : "正在为本机所有账户注册 WordGit 组件……";
            try
            {
                var text = await MachineRegistrationText("Register", en);
                if (!IsDisposed) log.Text = text;
            }
            catch (Exception error)
            {
                if (!IsDisposed) log.Text = (en ? "Operation failed: " : "操作未完成：") + error.Message;
            }
            finally
            {
                busy = false;
                if (!IsDisposed)
                {
                    progress.Visible = false;
                    ApplyLanguage();
                    foreach (var button in new[] { install, uninstall, check, close }) button.Enabled = true;
                    browse.Enabled = dataDirectory.Enabled = languagePicker.Enabled = repairLink.Enabled = true;
                }
            }
        }

        private async Task<string> MachineRegistrationText(string mode, bool en)
        {
            try
            {
                var result = await Task.Run(() => payload.RunMachineRegistration(mode));
                var text = result.Output.Trim();
                if (result.Code != 0)
                    text += en ? "\r\n\r\nOperation did not complete. Review the details above and try again." : "\r\n\r\n操作未完成。请根据上面的提示处理后重试。";
                return text;
            }
            catch (Win32Exception error)
            {
                if (error.NativeErrorCode != 1223) throw;
                return en ? "Administrator permission was not granted; nothing was changed." : "未获得管理员授权，没有做任何更改。";
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "/cleanup") return CleanupInstalledCopy(Int32.Parse(args[1]));
            if (args.Length == 3 && args[0] == "/machine-registration" && (args[1] == "Register" || args[1] == "Remove"))
                return MachineRegistration(args[1], args[2]);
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
                else MessageBox.Show(error.Message, "WordGit Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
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

        // The elevated half of Payload.RunMachineRegistration: its window is hidden and its output
        // cannot be redirected, so the script output goes to the file the caller reads back.
        private static int MachineRegistration(string mode, string outputFile)
        {
            ScriptResult result;
            try
            {
                using (var payload = Payload.Extract()) result = payload.Run("-MachineRegistration " + mode);
            }
            catch (Exception error) { result = new ScriptResult { Code = 1, Output = error.Message }; }
            try { File.WriteAllText(outputFile, result.Output, new UTF8Encoding(false)); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
            return result.Code;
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
