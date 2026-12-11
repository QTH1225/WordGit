using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace WordGitSetup
{
    internal static class SetupSmoke
    {
        private static IEnumerable<Control> All(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (var descendant in All(child)) yield return descendant;
            }
        }

        private static void VerifyDisclaimer(Payload payload, string output, bool english)
        {
            var docPath = english ? InstallDisclaimer.EnglishDocumentPath : InstallDisclaimer.DocumentPath;
            var markdown = File.ReadAllLines(Path.Combine(payload.Root, docPath));
            var expected = Regex.Replace(String.Join("\n", markdown.Skip(1)), @"(?m)^#### ", "");
            expected = Regex.Replace(expected, @"(?m)^- ", "• ").Replace("**", "").Replace("`", "").Replace("\\\n", "\n").Trim();
            foreach (var approve in new[] { false, true })
            using (var dialog = new InstallDisclaimer(payload.Root, english))
            {
                dialog.ShowInTaskbar = false;
                dialog.Opacity = 0;
                var text = All(dialog).OfType<RichTextBox>().Single();
                var agree = All(dialog).OfType<CheckBox>().Single();
                var proceed = (Button)dialog.AcceptButton;
                var cancel = (Button)dialog.CancelButton;
                Exception failure = null;
                dialog.Shown += (sender, args) => dialog.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (!text.ReadOnly || text.ScrollBars != RichTextBoxScrollBars.Vertical ||
                            text.Text.Replace("\r\n", "\n").Trim() != expected)
                            throw new Exception("Installer disclaimer does not display the full source text.");
                        if (agree.Checked || proceed.Enabled)
                            throw new Exception("The installer must start with consent unchecked.");
                        proceed.PerformClick();
                        if (dialog.DialogResult != DialogResult.None)
                            throw new Exception("The installer can proceed without consent.");

                        foreach (var size in new[] { dialog.Size, dialog.MinimumSize })
                        {
                            dialog.Size = size;
                            Application.DoEvents();
                            if (agree.Left != 0 || proceed.Left <= agree.Right || cancel.Left <= proceed.Right ||
                                cancel.Right != cancel.Parent.ClientSize.Width - cancel.Margin.Right)
                                throw new Exception("Disclaimer footer controls are clipped or misaligned.");
                            if (!approve && size != dialog.MinimumSize)
                            using (var bitmap = new Bitmap(dialog.Width, dialog.Height))
                            {
                                dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dialog.Size));
                                bitmap.Save(Path.Combine(output, english ? "setup-disclaimer-en.png" : "setup-disclaimer.png"));
                            }
                        }

                        agree.Checked = true;
                        if (!proceed.Enabled) throw new Exception("Consent did not enable Continue.");
                        agree.Checked = false;
                        if (proceed.Enabled) throw new Exception("Clearing consent did not disable Continue.");
                        if (approve) { agree.Checked = true; proceed.PerformClick(); }
                        else cancel.PerformClick();
                    }
                    catch (Exception error) { failure = error; dialog.Close(); }
                }));
                var result = dialog.ShowDialog();
                if (failure != null) throw failure;
                if (result != (approve ? DialogResult.OK : DialogResult.Cancel))
                    throw new Exception("The disclaimer returned the wrong installation decision.");
            }
        }

        private static void VerifySetupCancellation(Payload payload, SetupForm form)
        {
            // Fail safely if the real form ever calls the install script after cancellation.
            var invoked = Path.Combine(payload.Root, "installer-invoked");
            File.WriteAllText(Path.Combine(payload.Root, "install.ps1"),
                "[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'installer-invoked'), 'test')");
            var install = All(form).OfType<Button>().Single(button => button.Name == "installButton");
            All(form).Single(control => control.Name == "dataDirectory").Text =
                Path.Combine(payload.Root, "cancelled-data");
            var cancelled = false;
            form.Show();
            using (var timer = new Timer { Interval = 100 })
            {
                timer.Tick += (sender, args) =>
                {
                    timer.Stop();
                    var disclaimer = Application.OpenForms.OfType<InstallDisclaimer>().SingleOrDefault();
                    if (disclaimer == null) return;
                    cancelled = true;
                    ((Button)disclaimer.CancelButton).PerformClick();
                };
                timer.Start();
                install.PerformClick();
            }
            if (!cancelled || !form.IsDisposed || File.Exists(invoked))
                throw new Exception("Cancelling the disclaimer did not close Setup before installation.");
        }

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                Application.EnableVisualStyles();
                using (var payload = Payload.Extract())
                using (var form = new SetupForm(payload, false, false, "zh-CN"))
                {
                    VerifyDisclaimer(payload, args[0], false);
                    VerifyDisclaimer(payload, args[0], true);
                    form.ShowInTaskbar = false;
                    form.Opacity = 0;

                    var langPicker = All(form).OfType<ComboBox>().Single(box => box.Name == "setupLanguage");
                    var installBtn = All(form).OfType<Button>().Single(btn => btn.Name == "installButton");
                    if (langPicker.Items.Count != 3 || installBtn.Text != "安装 / 更新")
                        throw new Exception("Setup language picker did not initialize to Chinese.");

                    // Verify live switching to English and back without clipping.
                    foreach (var langIndex in new[] { 1, 2 })
                    {
                        langPicker.SelectedIndex = langIndex;
                        var expectedInstall = langIndex == 2 ? "Install / Update" : "安装 / 更新";
                        if (installBtn.Text != expectedInstall)
                            throw new Exception("Setup language switch did not update button captions.");
                        foreach (var size in new[] { new Size(626, 459), new Size(560, 400) })
                        {
                            form.Size = size;
                            form.Show();
                            Application.DoEvents();
                            form.PerformLayout();
                            var directory = All(form).Single(control => control.Name == "dataDirectory");
                            var tempBox = All(form).Single(control => control.Name == "tempDirectory");
                            if (!directory.Visible || directory.Text.Length == 0 || !directory.Parent.ClientRectangle.Contains(directory.Bounds))
                                throw new Exception("Missing or clipped data directory field.");
                            if (!tempBox.Visible || tempBox.Text.Length == 0 || !tempBox.Parent.ClientRectangle.Contains(tempBox.Bounds))
                                throw new Exception("Missing or clipped temporary directory field.");
                            foreach (var control in All(form).Where(control => control is Button || control is Label))
                                if (control.Visible && !control.Parent.ClientRectangle.Contains(control.Bounds))
                                    throw new Exception("Clipped setup control: " + control.Text);
                            // The log must stay readable at any text size (at least four lines).
                            var log = All(form).OfType<TextBox>().Single(box => box.Multiline);
                            if (log.ClientSize.Height < log.Font.Height * 4)
                                throw new Exception("Setup log is squeezed to " + log.ClientSize.Height + " px.");
                            using (var bitmap = new Bitmap(form.Width, form.Height))
                            {
                                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                                var suffix = langIndex == 2 ? "-en" : "";
                                bitmap.Save(Path.Combine(args[0], "setup-" + size.Width + suffix + ".png"));
                            }
                            form.Hide();
                        }
                    }
                    langPicker.SelectedIndex = 1;
                    VerifyTempRelocationAndFallback(payload);
                    VerifySetupCancellation(payload, form);
                }
                Console.WriteLine("PASS: setup embedded payload, configurable & fallback temp directory, bilingual UI & disclaimer consent, cancellation before installation, default/minimum layouts.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
        }

        private static void VerifyTempRelocationAndFallback(Payload payload)
        {
            var customBase = Path.Combine(Path.GetTempPath(), "WordGit-CustomTemp-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var blockedPath = Path.Combine(customBase, "blocked-file-as-dir");
            var previousRoot = payload.Root;
            var oldTemp = Environment.GetEnvironmentVariable("TEMP");
            var oldTmp = Environment.GetEnvironmentVariable("TMP");
            var oldWgTemp = Environment.GetEnvironmentVariable("WORDGIT_TEMP");
            var oldWgHome = Environment.GetEnvironmentVariable("WORDGIT_HOME");
            try
            {
                Directory.CreateDirectory(customBase);
                File.WriteAllText(blockedPath, "not-a-directory");

                // 1. Rejects an unwritable temp directory cleanly while keeping current extracted root intact.
                var rejected = false;
                try { payload.UseTempDirectory(blockedPath, false); }
                catch (InvalidOperationException) { rejected = true; }
                if (!rejected || payload.Root != previousRoot || !File.Exists(Path.Combine(payload.Root, "install.ps1")))
                    throw new Exception("Unwritable temp directory was not rejected cleanly.");

                // 2. Relocates extracted payload to a user-chosen temp directory and removes the old temp extraction.
                var relocatedTemp = Path.Combine(customBase, "user-selected-temp");
                payload.UseTempDirectory(relocatedTemp, false);
                if (!String.Equals(payload.TempBase, Path.GetFullPath(relocatedTemp), StringComparison.OrdinalIgnoreCase) ||
                    !payload.Root.StartsWith(Path.GetFullPath(relocatedTemp) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    !File.Exists(Path.Combine(payload.Root, "bin", "WordGit.dll")) ||
                    Directory.Exists(previousRoot))
                    throw new Exception("Payload did not relocate cleanly to the user-selected temporary directory.");

                // 3. Automatic fallback when system TEMP/TMP are unwritable.
                var fallbackHome = Path.Combine(customBase, "fallback-home");
                Environment.SetEnvironmentVariable("TEMP", blockedPath);
                Environment.SetEnvironmentVariable("TMP", blockedPath);
                Environment.SetEnvironmentVariable("WORDGIT_TEMP", null);
                Environment.SetEnvironmentVariable("WORDGIT_HOME", fallbackHome);
                string fallbackRoot;
                using (var fallbackPayload = Payload.Extract(null, false, false))
                {
                    fallbackRoot = fallbackPayload.Root;
                    var expectedBase = Path.GetFullPath(Path.Combine(fallbackHome, "temp"));
                    if (!String.Equals(fallbackPayload.TempBase, expectedBase, StringComparison.OrdinalIgnoreCase) ||
                        !File.Exists(Path.Combine(fallbackRoot, "install.ps1")))
                        throw new Exception("Payload.Extract did not fall back when system TEMP was unwritable.");
                }
                if (Directory.Exists(fallbackRoot))
                    throw new Exception("Fallback payload extraction folder was not cleaned up on Dispose.");
            }
            finally
            {
                Environment.SetEnvironmentVariable("TEMP", oldTemp);
                Environment.SetEnvironmentVariable("TMP", oldTmp);
                Environment.SetEnvironmentVariable("WORDGIT_TEMP", oldWgTemp);
                Environment.SetEnvironmentVariable("WORDGIT_HOME", oldWgHome);
                // Move payload back to normal system temp before caller disposes customBase.
                if (Directory.Exists(oldTemp)) payload.UseTempDirectory(oldTemp, false);
                try { if (Directory.Exists(customBase)) Directory.Delete(customBase, true); } catch { }
            }
        }
    }
}
