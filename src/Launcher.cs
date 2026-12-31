using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

class Launcher {
    const uint SetIconMessage = 0x0080;
    internal const string AccessDirectory = "QUICKMPV_ACCESS_DIRECTORY";

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr kind, IntPtr icon,
        uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")]
    static extern bool SetProcessDpiAwarenessContext(IntPtr context);

    static void ApplyWindowIcon(Process engine, string launcher, string iconPath) {
        if (!File.Exists(iconPath)) return;
        var wait = Stopwatch.StartNew();
        IntPtr window = IntPtr.Zero;
        while (!engine.HasExited && wait.ElapsedMilliseconds < 10000) {
            engine.Refresh();
            window = engine.MainWindowHandle;
            if (window != IntPtr.Zero) break;
            Thread.Sleep(75);
        }
        if (window == IntPtr.Zero) return;
        using (var small = new Icon(iconPath, SystemInformation.SmallIconSize))
        using (var large = new Icon(iconPath, SystemInformation.IconSize)) {
            IntPtr previous;
            SendMessageTimeout(window, SetIconMessage, IntPtr.Zero, small.Handle, 2, 1000, out previous);
            SendMessageTimeout(window, SetIconMessage, new IntPtr(1), large.Handle, 2, 1000, out previous);
            try { ShellIdentity.ApplyWindow(window,launcher,iconPath); }
            catch (SystemException error) { Debug.WriteLine(error.Message); }
            // The icons belong to this process and must remain valid while mpv owns the window.
            engine.WaitForExit();
        }
    }

    // Windows command-line quoting, including trailing backslashes and embedded quotes.
    internal static string Quote(string s) {
        var b = new System.Text.StringBuilder("\"");
        int n = 0;
        foreach (char c in s) {
            if (c == '\\') { n++; continue; }
            if (c == '"') { b.Append('\\', n * 2 + 1); b.Append(c); n = 0; continue; }
            b.Append('\\', n); n = 0; b.Append(c);
        }
        b.Append('\\', n * 2); b.Append('"'); return b.ToString();
    }
    internal static string CreatePrivateDirectory() {
        var permissions = new DirectorySecurity();
        permissions.SetAccessRuleProtection(true, false);
        using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            permissions.AddAccessRule(new FileSystemAccessRule(identity.User, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        string directory = Path.Combine(Path.GetTempPath(), "QuickMPV-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory, permissions);
        return directory;
    }
    [STAThread] static void Main(string[] args) {
        int playerId;
        string access = Environment.GetEnvironmentVariable(AccessDirectory);
        if (args.Length == 2 && args[0] == "--accessible-controls" && access != null &&
            Int32.TryParse(args[1], out playerId)) {
            try {
                Application.EnableVisualStyles();
                using (var player = Process.GetProcessById(playerId))
                using (var controls = new AccessibleControls(access, player))
                    Application.Run(controls);
            } catch (SystemException error) {
                Debug.WriteLine(error.Message);
                Environment.ExitCode = 1;
            }
            return;
        }
        string root = AppDomain.CurrentDomain.BaseDirectory;
        if ((args.Length == 1 || args.Length == 3 && args[1] == "--theme") && args[0] == "--cache-settings") {
            string rustBrowser = Path.Combine(root, "QuickMPV-Browser.exe");
            if (File.Exists(rustBrowser)) {
                using (Process.Start(new ProcessStartInfo(rustBrowser, "--cache 0 " + Quote(args.Length == 3 ? args[2] : "")) {
                    UseShellExecute = false, WorkingDirectory = root, CreateNoWindow = true
                })) { }
                return;
            }
            try { SetProcessDpiAwarenessContext(new IntPtr(-2)); }
            catch (EntryPointNotFoundException) { }
            ShellIdentity.ApplyProcess();
            Application.EnableVisualStyles();
            using (var settings = new CacheSettings(PlayerPalette.Load(root, args.Length == 3 ? args[2] : null)))
                Application.Run(settings);
            return;
        }
        if (args.Length > 0 && args[0] == "--browse") {
            try {
                string rustBrowser = Path.Combine(root, "QuickMPV-Browser.exe");
                if (File.Exists(rustBrowser)) {
                    var start = new ProcessStartInfo(rustBrowser,
                        Quote(args.Length > 1 ? args[1] : "") + " " + Quote(args.Length == 4 && args[2] == "--theme" ? args[3] : "")) {
                        UseShellExecute = false, WorkingDirectory = root, CreateNoWindow = true
                    };
                    using (Process.Start(start)) { }
                    return;
                }
                try { SetProcessDpiAwarenessContext(new IntPtr(-2)); }
                catch (EntryPointNotFoundException) { }
                ShellIdentity.ApplyProcess();
                Application.EnableVisualStyles();
                using (var browser = new MediaBrowser(root, args.Length > 1 ? args[1] : null,
                    args.Length == 4 && args[2] == "--theme" ? args[3] : null))
                    Application.Run(browser);
            } catch (Exception error) {
                MessageBox.Show(error.Message, "QuickMPV Media Browser");
            }
            return;
        }
        try {
            ShellIdentity.ApplyProcess();
            string arguments = "--config-dir=" + Quote(Path.Combine(root, "portable_config")) +
                CacheStorage.PreparePlayerArguments() + " --";
            if (!File.Exists(Path.Combine(root,"mpv.exe")) || !File.Exists(Path.Combine(root,"mpv.com"))) {
                string powershell=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");
                string updater=Path.Combine(root,@"portable_config\update-mpv.ps1");
                string bootstrap = args.Length > 0 ? " -Bootstrap" : "";
                using (Process setup = Process.Start(new ProcessStartInfo(powershell,
                    "-NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File " + Quote(updater) + bootstrap) {
                    UseShellExecute=false, WorkingDirectory=root, CreateNoWindow=true
                })) {
                    if (args.Length == 0) return;
                    setup.WaitForExit();
                    if (setup.ExitCode != 0 || !File.Exists(Path.Combine(root,"mpv.exe")) ||
                        !File.Exists(Path.Combine(root,"mpv.com"))) return;
                }
            }
            foreach (string arg in args) {
                Uri uri;
                bool isRemoteUri = Uri.TryCreate(arg, UriKind.Absolute, out uri) && !uri.IsFile;
                string media = isRemoteUri ? arg : Path.GetFullPath(arg);
                arguments += " " + Quote(media);
            }
            var start = new ProcessStartInfo(Path.Combine(root, "mpv.exe"), arguments) {
                UseShellExecute = false, WorkingDirectory = root, CreateNoWindow = true
            };
            string session = null;
            try {
                session = CreatePrivateDirectory();
                start.EnvironmentVariables[AccessDirectory] = session;
            } catch (SystemException error) { Debug.WriteLine(error.Message); }
            try {
                using (Process engine = Process.Start(start)) {
                    try {
                        ApplyWindowIcon(engine, Path.Combine(root,"QuickMPV.exe"), Path.Combine(root,"QuickMPV.ico"));
                    } catch (SystemException error) { Debug.WriteLine(error.Message); }
                    engine.WaitForExit();
                }
            } finally {
                if (session != null) {
                    try {
                        foreach (string name in new[] { "request.json", "request.json.tmp", "response.json", "response.json.tmp" })
                            File.Delete(Path.Combine(session,name));
                        Directory.Delete(session);
                    } catch (SystemException error) { Debug.WriteLine(error.Message); }
                }
            }
        } catch (Exception e) { MessageBox.Show(e.Message, "QuickMPV could not start"); }
    }
}
