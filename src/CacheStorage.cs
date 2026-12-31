using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class CacheStorage {
    internal static readonly string DefaultDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuickMPV");
    internal const string Browser = "browser-thumbnails-v1", Seek = "seek-previews-v1",
        Shaders = "mpv-shaders-v1", ColorProfiles = "mpv-icc-v1";
    const string Owner = ".quickmpv-generated-cache";
    static readonly string configuration = Path.Combine(DefaultDirectory, "cache-directory.txt");
    static readonly Regex browserName = new Regex(@"\A[0-9a-f]{64}\.jpg(?:\.[0-9a-f]{32}\.tmp)?\z", RegexOptions.IgnoreCase);
    static readonly Regex seekName = new Regex(@"\A(?:frame-[0-9a-f]{3}\.qmf|write-[0-9]+\.tmp)\z", RegexOptions.IgnoreCase);

    internal static string CurrentDirectory() {
        try {
            string path = File.ReadAllText(configuration).TrimEnd('\r', '\n');
            if (path.Length > 0 && Path.IsPathRooted(path)) return Path.GetFullPath(path);
        } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
        catch (NotSupportedException) { }
        return DefaultDirectory;
    }

    internal static void SaveDirectory(string path) {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(path);
        Directory.CreateDirectory(Path.Combine(path, Browser));
        Directory.CreateDirectory(Path.Combine(path, Seek));
        Directory.CreateDirectory(DefaultDirectory);
        string temporary = configuration + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllText(temporary, path, new UTF8Encoding(false));
            if (File.Exists(configuration)) File.Replace(temporary, configuration, null);
            else File.Move(temporary, configuration);
        } finally {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    static bool IsPlainDirectory(string path) {
        var info = new DirectoryInfo(path);
        return info.Exists && (info.Attributes & FileAttributes.ReparsePoint) == 0;
    }

    internal static string PreparePlayerArguments() {
        string path = CurrentDirectory();
        try { Directory.CreateDirectory(Path.Combine(path, Seek)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return RendererArgument(path, Shaders, "gpu-shader-cache-dir") +
               RendererArgument(path, ColorProfiles, "icc-cache-dir");
    }

    static string RendererArgument(string root, string name, string option) {
        try {
            string directory = Path.Combine(root, name);
            Directory.CreateDirectory(directory);
            if (!IsPlainDirectory(directory)) return "";
            string marker = Path.Combine(directory, Owner);
            if (!File.Exists(marker)) {
                if (Directory.EnumerateFileSystemEntries(directory).Any()) return "";
                using (File.Create(marker)) { }
            }
            return " --" + option + "=" + Launcher.Quote(directory);
        } catch (IOException) { return ""; }
        catch (UnauthorizedAccessException) { return ""; }
    }

    internal static int Clear(string root) {
        int skipped = 0;
        foreach (string name in new[] { Browser, Seek, Shaders, ColorProfiles }) {
            string directory = Path.Combine(root, name);
            if (!IsPlainDirectory(directory)) continue;
            bool renderer = name == Shaders || name == ColorProfiles;
            if (renderer && !File.Exists(Path.Combine(directory, Owner))) continue;
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles()) {
                if (file.Name == Owner || (file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (name == Browser && !browserName.IsMatch(file.Name)) continue;
                if (name == Seek && !seekName.IsMatch(file.Name)) continue;
                try { file.Delete(); }
                catch (IOException) { skipped++; }
                catch (UnauthorizedAccessException) { skipped++; }
            }
        }
        return skipped;
    }
}

internal sealed class CacheSettings : Form {
    readonly Font dialogFont = new Font("Segoe UI", 11f);
    readonly TextBox location = new TextBox { AccessibleName = "Cache folder path", Dock = DockStyle.Fill, ReadOnly = true };
    readonly Label status = new Label { AccessibleName = "Cache status", Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(3, 4, 3, 4) };
    readonly FlowLayoutPanel actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
    readonly Button clearButton;

    internal CacheSettings() : this(PlayerPalette.Load(AppDomain.CurrentDomain.BaseDirectory, null)) { }

    internal CacheSettings(PlayerPalette palette) {
        Text = "QuickMPV Cache";
        Font = dialogFont;
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(Math.Max(650, Font.Height * 35), Math.Max(242, Font.Height * 12 + 16));
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        if (!SystemInformation.HighContrast) {
            BackColor = palette.Background;
            ForeColor = palette.Text;
            status.ForeColor = palette.Muted;
        }
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(16) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var label = new Label { Text = "&Cache folder", AutoSize = true };
        layout.Controls.Add(label, 0, 0);
        layout.Controls.Add(MediaBrowser.FieldFrame(location, 0, true, palette), 0, 1);
        actions.Controls.Add(MediaBrowser.ActionButton("Choose folder…", Choose, true, palette));
        actions.Controls.Add(MediaBrowser.ActionButton("Open folder", OpenFolder, false, palette));
        actions.Controls.Add(MediaBrowser.ActionButton("Use default", delegate { Save(CacheStorage.DefaultDirectory); }, false, palette));
        layout.Controls.Add(actions, 0, 2);
        status.MinimumSize = new Size(0, Font.Height * 2 + 6);
        layout.Controls.Add(status, 0, 3);
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, RowCount = 1, ColumnCount = 2,
            Margin = new Padding(0, 4, 0, 0) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        clearButton = MediaBrowser.ActionButton("Clear cache…", Clear, false, palette);
        var close = MediaBrowser.ActionButton("Close", Close, false, palette);
        clearButton.Anchor = AnchorStyles.Left;
        footer.Controls.Add(clearButton, 0, 0);
        footer.Controls.Add(close, 1, 0);
        CancelButton = close;
        layout.Controls.Add(footer, 0, 4);
        Controls.Add(layout);
        RefreshLocation();
        Shown += delegate { MediaBrowser.ApplyCaption(Handle, palette); };
    }

    void RefreshLocation() { location.Text = CacheStorage.CurrentDirectory(); }

    void Choose() {
        try {
            string selected = WindowsFolderPicker.Choose(Handle, location.Text, "Choose a folder for the QuickMPV cache");
            if (selected != null) Save(selected);
        } catch (SystemException error) { status.Text = error.Message; }
    }

    async void Save(string path) {
        actions.Enabled = clearButton.Enabled = false;
        status.Text = "Preparing the cache folder…";
        try {
            await Task.Run(() => CacheStorage.SaveDirectory(path));
            if (IsDisposed) return;
            RefreshLocation();
            status.Text = "Cache folder saved. Renderer caches switch on the next player launch.";
        } catch (SystemException error) {
            if (!IsDisposed) status.Text = error.Message;
        } finally { if (!IsDisposed) actions.Enabled = clearButton.Enabled = true; }
    }

    void OpenFolder() {
        try {
            Directory.CreateDirectory(location.Text);
            Process.Start(new ProcessStartInfo(location.Text) { UseShellExecute = true });
        } catch (SystemException error) { status.Text = error.Message; }
    }

    async void Clear() {
        string path = location.Text;
        if (MessageBox.Show(this, "Remove generated thumbnails and renderer cache files from this folder?\n\n" + path,
            Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        actions.Enabled = clearButton.Enabled = false;
        status.Text = "Clearing generated cache files…";
        try {
            int skipped = await Task.Run(() => CacheStorage.Clear(path));
            if (!IsDisposed) status.Text = skipped == 0 ? "Cache cleared." :
                string.Format("Cache cleared. {0} in-use files could not be removed.", skipped);
        } catch (SystemException error) {
            if (!IsDisposed) status.Text = error.Message;
        } finally { if (!IsDisposed) actions.Enabled = clearButton.Enabled = true; }
    }

    protected override void Dispose(bool disposing) {
        base.Dispose(disposing);
        if (disposing) dialogFont.Dispose();
    }
}
