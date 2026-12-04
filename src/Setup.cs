using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Xml;
using Microsoft.Win32;

internal static class Setup {
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\QuickMPV";
    const string Manifest = "install-files.txt";
    const string Preferences = @"portable_config\quick-preferences.conf";
    const string Capabilities = @"Software\QuickMPV\Capabilities";
    const string VideoProgId = "QuickMPV.Video";
    const string AudioProgId = "QuickMPV.Audio";
    static readonly string[] VideoExtensions = { ".avi", ".m2ts", ".m4v", ".mkv", ".mov", ".mp4", ".mpeg", ".mpg", ".mts", ".ogv", ".webm", ".wmv" };
    static readonly string[] AudioExtensions = { ".aac", ".aiff", ".alac", ".flac", ".m4a", ".mka", ".mp3", ".ogg", ".opus", ".wav", ".wma" };

    internal static string SafePath(string root, string relative) {
        string prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string target = Path.GetFullPath(Path.Combine(prefix, relative));
        if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(relative) || relative.Contains(":"))
            throw new InvalidDataException("Invalid installer file path");
        return target;
    }

    internal static void InstallFiles(string target, Stream payload) {
        Directory.CreateDirectory(target);
        string stage = Path.Combine(target, ".setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        var files = new List<string>();
        var changed = new List<KeyValuePair<string,string>>();
        try {
            using (var zip = new ZipArchive(payload, ZipArchiveMode.Read)) {
                foreach (var entry in zip.Entries) {
                    if (String.IsNullOrEmpty(entry.Name)) continue;
                    string name = entry.FullName.Replace('/', '\\');
                    string path = SafePath(stage, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    entry.ExtractToFile(path);
                    files.Add(name);
                }
            }
            bool installed = File.Exists(Path.Combine(target, Manifest));
            bool keepEngine = installed && File.Exists(Path.Combine(target,"mpv.exe")) && File.Exists(Path.Combine(target,"mpv.com"));
            string prefs = SafePath(stage, Preferences);
            File.WriteAllText(prefs, "# Managed by QuickMPV Preferences.\r\n");
            files.Add(Preferences);
            var managed = files.FindAll(name => name != Preferences);
            // First launch of an engine-free build can add these files later.
            foreach (string name in new[] { "mpv.exe", "mpv.com" })
                if (!managed.Contains(name)) managed.Add(name);
            File.WriteAllLines(Path.Combine(stage, Manifest), managed);
            files.Add(Manifest);

            foreach (string name in files) {
                string path = SafePath(target, name);
                if ((keepEngine && (name == "mpv.exe" || name == "mpv.com")) ||
                    (name == @"portable_config\mpv.conf" && File.Exists(path)) ||
                    (name == Preferences && File.Exists(path))) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string staged = SafePath(stage, name);
                string backup = File.Exists(path) ? Path.Combine(stage, Guid.NewGuid().ToString("N") + ".bak") : null;
                if (backup == null) File.Move(staged, path);
                else File.Replace(staged, path, backup);
                changed.Add(new KeyValuePair<string,string>(path, backup));
            }
        } catch {
            for (int i = changed.Count - 1; i >= 0; i--) {
                var entry = changed[i];
                if (entry.Value == null) File.Delete(entry.Key);
                else File.Replace(entry.Value, entry.Key, null);
            }
            throw;
        } finally {
            Directory.Delete(stage, true);
        }
    }

    static void RegisterMediaType(RegistryKey user, RegistryKey associations, string target,
        string progId, string description, string[] extensions) {
        string progIdKey = @"Software\Classes\" + progId;
        using (RegistryKey key = user.CreateSubKey(progIdKey)) key.SetValue("", description);
        using (RegistryKey icon = user.CreateSubKey(progIdKey + @"\DefaultIcon"))
            icon.SetValue("", "\"" + Path.Combine(target, "QuickMPV.ico") + "\",0");
        using (RegistryKey command = user.CreateSubKey(progIdKey + @"\shell\open\command"))
            command.SetValue("", "\"" + Path.Combine(target, "QuickMPV.exe") + "\" \"%1\"");
        foreach (string extension in extensions) {
            associations.SetValue(extension, progId);
            using (RegistryKey openWith = user.CreateSubKey(@"Software\Classes\" + extension + @"\OpenWithProgids"))
                openWith.SetValue(progId, new byte[0], RegistryValueKind.None);
        }
    }

    internal static void RegisterMediaAssociations(RegistryKey user, string target) {
        using (RegistryKey capabilities = user.CreateSubKey(Capabilities)) {
            capabilities.SetValue("ApplicationName", "QuickMPV");
            capabilities.SetValue("ApplicationDescription", "Play audio and video files with QuickMPV.");
            capabilities.SetValue("ApplicationIcon", "\"" + Path.Combine(target, "QuickMPV.ico") + "\",0");
            using (RegistryKey associations = capabilities.CreateSubKey("FileAssociations")) {
                RegisterMediaType(user, associations, target, VideoProgId, "QuickMPV video file", VideoExtensions);
                RegisterMediaType(user, associations, target, AudioProgId, "QuickMPV audio file", AudioExtensions);
            }
        }
        using (RegistryKey applications = user.CreateSubKey(@"Software\RegisteredApplications"))
            applications.SetValue("QuickMPV", Capabilities);
    }

    static void Register(string target) {
        string launcher = Path.Combine(target, "QuickMPV.exe");
        string icon = Path.Combine(target, "QuickMPV.ico");
        string uninstall = Path.Combine(target, "Uninstall-QuickMPV.ps1");
        string powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKey)) {
            key.SetValue("DisplayName", "QuickMPV");
            key.SetValue("DisplayVersion", Assembly.GetExecutingAssembly().GetName().Version.ToString(3));
            key.SetValue("DisplayIcon", icon + ",0");
            key.SetValue("InstallLocation", target);
            key.SetValue("UninstallString", "\"" + powershell + "\" -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"" + uninstall + "\"");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        string shortcutPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "QuickMPV.lnk");
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic shortcut = shell.CreateShortcut(shortcutPath);
        shortcut.TargetPath = launcher;
        shortcut.IconLocation = icon + ",0";
        shortcut.WorkingDirectory = target;
        shortcut.Description = "QuickMPV";
        shortcut.Save();
        try { ShellIdentity.ApplyShortcut(shortcutPath); }
        catch (SystemException error) { Debug.WriteLine(error.Message); }
    }

    static void WriteAssociations(XmlWriter writer, string progId, string[] extensions) {
        foreach (string extension in extensions) {
            writer.WriteStartElement("Association");
            writer.WriteAttributeString("Identifier", extension);
            writer.WriteAttributeString("ProgId", progId);
            writer.WriteAttributeString("ApplicationName", "QuickMPV");
            writer.WriteAttributeString("Suggested", "true");
            writer.WriteEndElement();
        }
    }

    internal static void WriteDefaultAssociations(string path) {
        using (var writer = XmlWriter.Create(path, new XmlWriterSettings { Indent = true })) {
            writer.WriteStartDocument();
            writer.WriteStartElement("DefaultAssociations");
            writer.WriteAttributeString("Version", "1");
            WriteAssociations(writer, VideoProgId, VideoExtensions);
            WriteAssociations(writer, AudioProgId, AudioExtensions);
            writer.WriteEndElement();
            writer.WriteEndDocument();
        }
    }

    static void ExportDefaultAssociations() {
        using (var dialog = new SaveFileDialog {
            Title = "Export QuickMPV default associations for managed Windows PCs",
            FileName = "QuickMPV-DefaultAssociations.xml", DefaultExt = "xml", Filter = "XML files (*.xml)|*.xml"
        }) {
            if (dialog.ShowDialog() != DialogResult.OK) return;
            try { WriteDefaultAssociations(dialog.FileName); }
            catch (IOException error) { MessageBox.Show(error.Message, "Could not export QuickMPV defaults", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            catch (UnauthorizedAccessException error) { MessageBox.Show(error.Message, "Could not export QuickMPV defaults", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
    }

    static Bitmap ReadSetupLogo(int side) {
        using (var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("QuickMPV.Payload"))
        using (var archive = new ZipArchive(payload, ZipArchiveMode.Read))
        using (var entry = archive.GetEntry("QuickMPV.ico").Open())
        using (var data = new MemoryStream()) {
            entry.CopyTo(data);
            data.Position = 0;
            int sourceSide = side <= 64 ? 64 : side <= 128 ? 128 : 256;
            using (var icon = new Icon(data, sourceSide, sourceSide))
            using (var source = icon.ToBitmap()) {
                var bitmap = new Bitmap(side, side);
                using (var graphics = Graphics.FromImage(bitmap)) {
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.DrawImage(source, 0, 0, side, side);
                }
                return bitmap;
            }
        }
    }

    sealed class DpiDialog : Form {
        const int DpiChangedMessage = 0x02E0;
        int currentDpi;
        internal Action<int> Rebuild;

        [DllImport("user32.dll")]
        static extern uint GetDpiForWindow(IntPtr window);

        protected override void OnLoad(EventArgs e) {
            int dpi;
            try { dpi = (int)GetDpiForWindow(Handle); }
            catch (EntryPointNotFoundException) {
                using (var graphics = CreateGraphics()) dpi = (int)graphics.DpiX;
            }
            ScaleTo(dpi > 0 ? dpi : 96);
            CenterToScreen();
            base.OnLoad(e);
        }

        protected override void WndProc(ref Message message) {
            if (message.Msg != DpiChangedMessage || currentDpi == 0) {
                base.WndProc(ref message);
                return;
            }
            int dpi = (int)(message.WParam.ToInt64() & 0xffff);
            var origin = new Point(Marshal.ReadInt32(message.LParam), Marshal.ReadInt32(message.LParam, sizeof(int)));
            ScaleTo(dpi);
            Location = origin;
            message.Result = IntPtr.Zero;
        }

        void ScaleTo(int dpi) {
            if (dpi <= 0 || dpi == currentDpi) return;
            currentDpi = dpi;
            Rebuild(dpi);
        }
    }

    static DialogResult ShowInstallOptions(string target, out bool associateMedia, out bool exportDefaults) {
        bool highContrast = SystemInformation.HighContrast;
        Color navy = highContrast ? SystemColors.Window : Color.FromArgb(20, 37, 77);
        Color headerText = highContrast ? SystemColors.WindowText : Color.FromArgb(238, 240, 255);
        Color headerMuted = highContrast ? SystemColors.WindowText : Color.FromArgb(195, 203, 239);
        Color page = highContrast ? SystemColors.Window : Color.FromArgb(248, 249, 253);
        Color text = highContrast ? SystemColors.WindowText : Color.FromArgb(20, 37, 77);
        Color muted = highContrast ? SystemColors.WindowText : Color.FromArgb(76, 88, 117);
        Color divider = highContrast ? SystemColors.WindowText : Color.FromArgb(218, 224, 239);
        using (Icon icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location))
        using (var dialog = new DpiDialog {
            Text = "QuickMPV Setup", FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen, MaximizeBox = false, MinimizeBox = false,
            Icon = icon, BackColor = page, ForeColor = text, AutoScaleMode = AutoScaleMode.None,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink
        }) {
            CheckBox association = null, export = null;
            Button install = null, cancel = null;
            dialog.Rebuild = delegate(int dpi) {
                bool registerChecked = association != null && association.Checked;
                bool exportChecked = export != null && export.Checked;
                Control previousFocus = dialog.ActiveControl;
                bool focusRegister = previousFocus == association && association != null;
                bool focusExport = previousFocus == export && export != null;
                bool focusCancel = previousFocus == cancel && cancel != null;
                var previousLayout = dialog.Controls.Count > 0 ? dialog.Controls[0] : null;
                var px = new Func<int,int>(value => (value * dpi + 48) / 96);
                var pad = new Func<int,int,int,int,Padding>((l,t,r,b) => new Padding(px(l),px(t),px(r),px(b)));
                const string face = "Segoe UI";
                var bodyFont = new Font(face, 10f * dpi / 72, FontStyle.Regular, GraphicsUnit.Pixel);
                var titleFont = new Font(face, 23f * dpi / 72, FontStyle.Bold, GraphicsUnit.Pixel);
                var headingFont = new Font(face, 10f * dpi / 72, FontStyle.Bold, GraphicsUnit.Pixel);
                Bitmap logo = ReadSetupLogo(px(56));
                dialog.SuspendLayout();
                dialog.Font = bodyFont;
                var layout = new TableLayoutPanel {
                    AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Dock = DockStyle.Fill, ColumnCount = 1
                };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, px(552)));
                layout.Disposed += delegate {
                    logo.Dispose();
                    bodyFont.Dispose();
                    titleFont.Dispose();
                    headingFont.Dispose();
                };

                var header = new TableLayoutPanel {
                    AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2,
                    Margin = Padding.Empty, Padding = pad(24, 20, 24, 21),
                    BackColor = navy, ForeColor = headerText
                };
                header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                var mark = new PictureBox {
                    Image = logo, SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(px(56), px(56)),
                    Margin = pad(0, 3, 14, 0), TabStop = false
                };
                header.Controls.Add(mark, 0, 0);
                header.SetRowSpan(mark, 2);
                header.Controls.Add(new Label {
                    Text = "Install QuickMPV", AutoSize = true, Font = titleFont, Margin = Padding.Empty
                }, 1, 0);
                header.Controls.Add(new Label {
                    Text = "Set up the media player for your Windows account.",
                    AutoSize = true, ForeColor = headerMuted, Margin = pad(1, 2, 0, 0)
                }, 1, 1);

                const string associationHelp = "Makes QuickMPV available in Windows Default apps.";
                const string exportHelp = "Saves a policy file for administrators to deploy.";
                association = new CheckBox {
                    Text = "Register QuickMPV for audio and video files", AccessibleDescription = associationHelp,
                    AutoSize = true, Margin = pad(0, 0, 0, 1), Checked = registerChecked
                };
                export = new CheckBox {
                    Text = "Export default associations XML for managed Windows PCs", AccessibleDescription = exportHelp,
                    AutoSize = true, Margin = pad(0, 0, 0, 1), Checked = exportChecked
                };
                var content = new TableLayoutPanel {
                    AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 1,
                    Padding = pad(25, 21, 25, 22), Margin = Padding.Empty
                };
                content.Controls.Add(new Label {
                    Text = "Install location", Font = headingFont, AutoSize = true, Margin = pad(0, 0, 0, 6)
                });
                content.Controls.Add(new Label {
                    Text = target, UseMnemonic = false, AutoSize = true, MaximumSize = new Size(px(502), 0),
                    MinimumSize = new Size(px(502), 0), Padding = pad(10, 7, 10, 7),
                    Margin = pad(0, 0, 0, 18), ForeColor = muted,
                    BackColor = highContrast ? SystemColors.Window : Color.FromArgb(232, 237, 249)
                });
                content.Controls.Add(new Label {
                    Text = "Optional setup", Font = headingFont, AutoSize = true, Margin = pad(0, 0, 0, 9)
                });
                content.Controls.Add(association);
                content.Controls.Add(new Label {
                    Text = associationHelp, ForeColor = muted, AutoSize = true, Margin = pad(21, 0, 0, 10)
                });
                content.Controls.Add(export);
                content.Controls.Add(new Label {
                    Text = exportHelp, ForeColor = muted, AutoSize = true, Margin = pad(21, 0, 0, 0)
                });

                install = new Button {
                    Text = "&Install", MinimumSize = new Size(px(110), px(34)), AutoSize = true,
                    DialogResult = DialogResult.OK, Margin = Padding.Empty
                };
                cancel = new Button {
                    Text = "&Cancel", MinimumSize = new Size(px(90), px(34)), AutoSize = true,
                    DialogResult = DialogResult.Cancel, Margin = pad(0, 0, 8, 0)
                };
                if (!highContrast) {
                    install.FlatStyle = FlatStyle.Flat;
                    install.BackColor = Color.FromArgb(61, 71, 158);
                    install.ForeColor = Color.White;
                    install.FlatAppearance.BorderColor = install.BackColor;
                    install.FlatAppearance.MouseOverBackColor = Color.FromArgb(71, 83, 178);
                    install.FlatAppearance.MouseDownBackColor = Color.FromArgb(47, 56, 133);
                    cancel.FlatStyle = FlatStyle.Flat;
                    cancel.BackColor = Color.White;
                    cancel.FlatAppearance.BorderColor = divider;
                }
                var buttons = new FlowLayoutPanel {
                    AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false,
                    Margin = pad(25, 13, 25, 14)
                };
                buttons.Controls.Add(cancel);
                buttons.Controls.Add(install);
                layout.Controls.Add(header);
                layout.Controls.Add(content);
                layout.Controls.Add(new Panel { Height = 1, Dock = DockStyle.Fill, BackColor = divider, Margin = Padding.Empty });
                layout.Controls.Add(buttons);
                if (previousLayout != null) previousLayout.Dispose();
                dialog.Controls.Add(layout);
                dialog.AcceptButton = install;
                dialog.CancelButton = cancel;
                dialog.ResumeLayout(true);
                dialog.ActiveControl = focusRegister ? (Control)association : focusExport ? (Control)export :
                    focusCancel ? (Control)cancel : install;
            };
            DialogResult result = dialog.ShowDialog();
            associateMedia = association.Checked;
            exportDefaults = export.Checked;
            return result;
        }
    }

    [STAThread] static void Main() {
        Application.EnableVisualStyles();
        string target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "QuickMPV");
        bool associateMedia, exportDefaults;
        if (ShowInstallOptions(target, out associateMedia, out exportDefaults) != DialogResult.OK) return;
        try {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("QuickMPV.Payload")) InstallFiles(target, stream);
            Register(target);
            if (associateMedia) {
                RegisterMediaAssociations(Registry.CurrentUser, target);
                ShellIdentity.NotifyAssociationsChanged();
            }
            if (exportDefaults) ExportDefaultAssociations();
            if (associateMedia && MessageBox.Show("QuickMPV is installed. Open Windows Default apps to choose it for audio and video files?",
                "QuickMPV Setup", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes) {
                try { Process.Start("ms-settings:defaultapps?registeredAppUser=QuickMPV"); }
                catch (System.ComponentModel.Win32Exception) { Process.Start("ms-settings:defaultapps"); }
            } else if (MessageBox.Show("QuickMPV is installed. Open it now?", "QuickMPV Setup",
                MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                Process.Start(Path.Combine(target, "QuickMPV.exe"));
        } catch (Exception error) {
            MessageBox.Show(error.Message, "QuickMPV Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
