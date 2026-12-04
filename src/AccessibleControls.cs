using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using System.Windows.Automation.Provider;
using System.Windows.Forms;

// The visual overlay stays in mpv. Standard Windows controls expose the same
// player and settings to Narrator, NVDA, and other Windows accessibility clients.
internal sealed class AccessibleControls : Form {
    public sealed class Snapshot {
        public string Title { get; set; }
        public bool Idle { get; set; }
        public bool Paused { get; set; }
        public bool Muted { get; set; }
        public bool Fullscreen { get; set; }
        public bool Seekable { get; set; }
        public decimal Duration { get; set; }
        public decimal Position { get; set; }
        public decimal Volume { get; set; }
        public string[][] Options { get; set; }
        public Category[] Categories { get; set; }
        public string Feedback { get; set; }
    }

    public sealed class Category {
        public string Name { get; set; }
        public Setting[] Rows { get; set; }
    }

    public sealed class Setting {
        public string Name { get; set; }
        public string Value { get; set; }
        public int Current { get; set; }
        public string[] Choices { get; set; }
        public bool Action { get; set; }
        public string Help { get; set; }
        public string Timing { get; set; }
    }

    const string WindowTitle = "QuickMPV Accessible Controls";
    readonly string request, response;
    readonly Process player;
    readonly Timer pump = new Timer { Interval = 85 };
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    readonly Queue<object> pending = new Queue<object>();
    readonly Stopwatch poll = Stopwatch.StartNew();
    readonly Font interfaceFont = new Font("Segoe UI", 10f);
    readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
    readonly TabPage playback = new TabPage("Playback");
    readonly TabPage preferences = new TabPage("Preferences");
    readonly Label media = new Label { AutoEllipsis = true, Dock = DockStyle.Fill, UseMnemonic = false };
    readonly Label details = new Label { Dock = DockStyle.Fill, AutoEllipsis = true };
    readonly StatusLabel status = new StatusLabel { Dock = DockStyle.Fill, AutoEllipsis = true };
    readonly ListBox options = new ListBox { AccessibleName = "Playback options", Dock = DockStyle.Fill };
    readonly ListBox categories = new ListBox { AccessibleName = "Preference categories", Dock = DockStyle.Fill };
    readonly ListBox settings = new ListBox { AccessibleName = "Settings in selected category", Dock = DockStyle.Fill, HorizontalScrollbar = true };
    readonly ListBox values = new ListBox { AccessibleName = "Setting values", Dock = DockStyle.Fill, HorizontalScrollbar = true };
    readonly TextBox position = new TextBox { AccessibleName = "Playback position in seconds", Width = 85 };
    readonly TrackBar volume = new TrackBar {
        AccessibleName = "Volume percent", Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10,
        TickStyle = TickStyle.None, AutoSize = false, Width = 230, Height = 32
    };
    readonly Label volumePercent = new Label { AutoSize = true, Margin = new Padding(3, 7, 3, 3) };
    readonly Button open, play, mute, fullscreen, seek, runOption, apply;
    Snapshot state;
    Category[] catalog;
    bool updating, waiting;
    bool updatingPosition, positionEdited;
    int displayedVolume;
    int? pendingVolume;
    bool volumeInFlight;
    Stopwatch closing;
    int displayedCategory = -1, displayedRow = -1;

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr window);

    sealed class StatusLabel : Label {
        const int GetObject = 0x003D;
        StatusProvider provider;

        internal void Report(string message) {
            if (Text == message) return;
            Text = message;
            if (!IsHandleCreated) return;
            if (provider == null) provider = new StatusProvider(Handle);
            provider.Message = message;
            if (AutomationInteropProvider.ClientsAreListening) {
                AutomationEvent changed = AutomationElementIdentifiers.LiveRegionChangedEvent;
                AutomationInteropProvider.RaiseAutomationEvent(changed, provider, new AutomationEventArgs(changed));
            }
        }

        protected override void WndProc(ref Message message) {
            if (message.Msg == GetObject && message.LParam.ToInt64() == AutomationInteropProvider.RootObjectId) {
                if (provider == null) provider = new StatusProvider(message.HWnd) { Message = Text };
                message.Result = AutomationInteropProvider.ReturnRawElementProvider(
                    message.HWnd, message.WParam, message.LParam, provider);
                return;
            }
            base.WndProc(ref message);
        }

        protected override void OnHandleDestroyed(EventArgs e) {
            provider = null;
            base.OnHandleDestroyed(e);
        }

        sealed class StatusProvider : IRawElementProviderSimple {
            readonly IntPtr handle;
            internal volatile string Message = String.Empty;
            internal StatusProvider(IntPtr handle) { this.handle = handle; }
            public ProviderOptions ProviderOptions { get { return ProviderOptions.ServerSideProvider; } }
            public IRawElementProviderSimple HostRawElementProvider {
                get { return AutomationInteropProvider.HostProviderFromHandle(handle); }
            }
            public object GetPatternProvider(int patternId) { return null; }
            public object GetPropertyValue(int propertyId) {
                if (propertyId == AutomationElementIdentifiers.NameProperty.Id) return Message;
                if (propertyId == AutomationElementIdentifiers.ControlTypeProperty.Id) return ControlType.Text.Id;
                if (propertyId == AutomationElementIdentifiers.LiveSettingProperty.Id) return 1; // Polite
                if (propertyId == AutomationElementIdentifiers.IsControlElementProperty.Id ||
                    propertyId == AutomationElementIdentifiers.IsContentElementProperty.Id) return true;
                return null;
            }
        }
    }

    internal AccessibleControls(string folder, Process player) {
        this.player = player;
        request = Path.Combine(folder, "request.json");
        response = Path.Combine(folder, "response.json");
        Text = WindowTitle;
        AccessibleName = WindowTitle;
        Font = interfaceFont;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(645, 444);
        MinimumSize = new Size(560, 400);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        KeyPreview = true;

        open = ButtonFor("Open files…", ChooseFiles);
        play = ButtonFor("Play", delegate { Command("play"); });
        mute = ButtonFor("Mute", delegate { Command("mute"); });
        fullscreen = ButtonFor("Fullscreen", delegate { Command("fullscreen"); });
        seek = ButtonFor("Seek", Seek);
        runOption = ButtonFor("Use selected option", RunOption);
        apply = ButtonFor("Apply", ApplySetting);
        BuildPlayback();
        BuildPreferences();
        tabs.TabPages.AddRange(new[] { playback, preferences });
        var layout = Column(3);
        layout.Padding = new Padding(12);
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(tabs, 0, 0);
        layout.Controls.Add(status, 0, 1);
        var close = ButtonFor("Close controls", Close);
        close.Anchor = AnchorStyles.Right;
        close.DialogResult = DialogResult.Cancel;
        layout.Controls.Add(close, 0, 2);
        Controls.Add(layout);
        CancelButton = close;
        AcceptButton = open;
        categories.SelectedIndexChanged += delegate { if (!updating) ShowCategory(); };
        settings.SelectedIndexChanged += delegate { if (!updating) ShowSetting(); };
        options.DoubleClick += delegate { RunOption(); };
        options.KeyDown += delegate(object sender, KeyEventArgs e) {
            if (e.KeyCode == Keys.Enter) { RunOption(); e.SuppressKeyPress = true; }
        };
        settings.KeyDown += delegate(object sender, KeyEventArgs e) {
            if (e.KeyCode != Keys.Enter || CurrentSetting == null) return;
            if (CurrentSetting.Action) ApplySetting();
            else values.Focus();
            e.SuppressKeyPress = true;
        };
        values.DoubleClick += delegate { ApplySetting(); };
        position.TextChanged += delegate { if (!updatingPosition) positionEdited = true; };
        tabs.SelectedIndexChanged += delegate { AcceptButton = tabs.SelectedTab == preferences ? apply : open; };
        pump.Tick += delegate { Exchange(); };
        Shown += delegate {
            Activate();
            open.Focus();
            status.Report("Connecting to QuickMPV.");
            Enqueue(new { kind = "snapshot", catalog = true });
            pump.Start();
        };
        FormClosed += delegate {
            pump.Dispose();
            if (!player.HasExited) {
                player.Refresh();
                if (player.MainWindowHandle != IntPtr.Zero) SetForegroundWindow(player.MainWindowHandle);
            }
        };
        foreach (var control in new Control[] { open, play, mute, fullscreen, seek, volume, runOption, apply })
            control.Enabled = false;
    }

    protected override void Dispose(bool disposing) {
        base.Dispose(disposing);
        if (disposing) interfaceFont.Dispose();
    }

    protected override void OnFormClosing(FormClosingEventArgs e) {
        if (e.CloseReason == CloseReason.UserClosing && !player.HasExited) {
            ReadVolumeInput();
            if (pendingVolume.HasValue || volumeInFlight) {
                if (closing == null) closing = Stopwatch.StartNew();
                if (closing.ElapsedMilliseconds < 500) e.Cancel = true;
            }
        }
        base.OnFormClosing(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) {
        if (keyData == Keys.F6) { Close(); return true; }
        if (keyData == (Keys.Control | Keys.Oemcomma)) {
            tabs.SelectedTab = preferences;
            categories.Focus();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    static TableLayoutPanel Column(int rows) {
        return new TableLayoutPanel { ColumnCount = 1, RowCount = rows, Dock = DockStyle.Fill };
    }

    static Button ButtonFor(string name, Action action) {
        var button = new Button { Text = name, AutoSize = true };
        button.Click += delegate { action(); };
        return button;
    }

    void Seek() {
        decimal value;
        if (Decimal.TryParse(position.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out value) &&
            value >= 0 && value <= state.Duration) {
            Command("seek", value);
            positionEdited = false;
        } else status.Report("Enter a number from zero to " + Math.Floor(state.Duration) + ".");
    }

    void ReadVolumeInput() {
        int value = volume.Value;
        if (!volume.Enabled || value == displayedVolume) return;
        displayedVolume = value;
        pendingVolume = value;
        volumePercent.Text = value + "%";
    }

    static FlowLayoutPanel Line(params Control[] children) {
        var line = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        line.Controls.AddRange(children);
        return line;
    }

    static Label Caption(string text) {
        return new Label { Text = text, AutoSize = true, Margin = new Padding(3, 7, 3, 3) };
    }

    void BuildPlayback() {
        var page = Column(7);
        page.Padding = new Padding(10);
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        for (int i=0; i<4; i++) page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.Controls.Add(media, 0, 0);
        page.Controls.Add(Line(open, play, mute, fullscreen), 0, 1);
        page.Controls.Add(Line(Caption("Position (seconds)"), position, seek), 0, 2);
        page.Controls.Add(Line(Caption("Volume"), volume, volumePercent), 0, 3);
        page.Controls.Add(Caption("Playback options"), 0, 4);
        page.Controls.Add(options, 0, 5);
        page.Controls.Add(Line(runOption), 0, 6);
        playback.Controls.Add(page);
    }

    void BuildPreferences() {
        var page = new TableLayoutPanel { ColumnCount = 3, RowCount = 4, Dock = DockStyle.Fill, Padding = new Padding(10) };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 23));
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 49));
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.Controls.Add(Caption("Category"), 0, 0);
        page.Controls.Add(Caption("Setting"), 1, 0);
        page.Controls.Add(Caption("Value"), 2, 0);
        page.Controls.Add(categories, 0, 1);
        page.Controls.Add(settings, 1, 1);
        page.Controls.Add(values, 2, 1);
        page.Controls.Add(details, 0, 2);
        page.SetColumnSpan(details, 3);
        page.Controls.Add(Line(apply), 2, 3);
        preferences.Controls.Add(page);
    }

    Setting CurrentSetting {
        get {
            if (catalog == null || categories.SelectedIndex < 0 || settings.SelectedIndex < 0) return null;
            return catalog[categories.SelectedIndex].Rows[settings.SelectedIndex];
        }
    }

    static void UpdateItems(ListBox list, IEnumerable<string> descriptions, int selected) {
        string[] items = descriptions.ToArray();
        if (items.Length == list.Items.Count) {
            for (int i=0; i<items.Length; i++)
                if ((string)list.Items[i] != items[i]) list.Items[i] = items[i];
        } else {
            list.Items.Clear();
            list.Items.AddRange(items);
        }
        if (items.Length > 0) list.SelectedIndex = Math.Min(Math.Max(selected, 0), items.Length - 1);
    }

    void ShowCategory() {
        if (catalog == null || categories.SelectedIndex < 0) return;
        displayedCategory = categories.SelectedIndex;
        updating = true;
        UpdateItems(settings, catalog[categories.SelectedIndex].Rows.Select(row =>
            String.IsNullOrEmpty(row.Value) ? row.Name : row.Name + " — " + row.Value), 0);
        updating = false;
        ShowSetting();
    }

    void ShowSetting() {
        Setting row = CurrentSetting;
        if (row == null) return;
        displayedRow = settings.SelectedIndex;
        details.Text = String.Join(" ", new[] { row.Help, row.Timing }.Where(s => !String.IsNullOrEmpty(s)));
        values.Items.Clear();
        values.Enabled = !row.Action && row.Choices != null && row.Choices.Length != 0;
        values.AccessibleName = row.Name + " value";
        values.AccessibleDescription = details.Text;
        if (values.Enabled) {
            values.Items.AddRange(row.Choices);
            values.SelectedIndex = row.Current - 1;
        }
        apply.Text = row.Action ? "Open" : "Apply";
        apply.Enabled = row.Action || values.SelectedIndex >= 0;
    }

    void ApplySetting() {
        Setting row = CurrentSetting;
        if (row == null || (!row.Action && values.SelectedIndex < 0)) return;
        Enqueue(new { kind = row.Action ? "setting-action" : "setting", category = categories.SelectedIndex + 1,
            row = settings.SelectedIndex + 1, choice = values.SelectedIndex + 1 });
    }

    void RunOption() {
        if (state != null && options.SelectedIndex >= 0) Command(state.Options[options.SelectedIndex][0]);
    }

    void ChooseFiles() {
        using (var picker = new OpenFileDialog { Title = "Open media in QuickMPV", Filter = "All files|*.*", Multiselect = true }) {
            if (picker.ShowDialog(this) == DialogResult.OK) Enqueue(new { kind = "open", files = picker.FileNames });
        }
    }

    void Command(string id, decimal value = 0) {
        Enqueue(new { kind = "playback", id = id, value = value });
    }

    void Enqueue(object message) { pending.Enqueue(message); }

    void Display(Snapshot next) {
        bool first = state == null;
        state = next;
        if (media.Text != state.Title) media.Text = state.Title;
        open.Enabled = true;
        play.Enabled = !state.Idle;
        play.Text = state.Paused ? "Play" : "Pause";
        mute.Enabled = !state.Idle;
        mute.Text = state.Muted ? "Unmute" : "Mute";
        fullscreen.Enabled = true;
        fullscreen.Text = state.Fullscreen ? "Exit fullscreen" : "Fullscreen";
        position.Enabled = seek.Enabled = !state.Idle && state.Seekable;
        volume.Enabled = !state.Idle;
        if (!pendingVolume.HasValue) {
            displayedVolume = (int)Math.Max(volume.Minimum, Math.Min(volume.Maximum, Math.Round(state.Volume)));
            volume.Value = displayedVolume;
            volumePercent.Text = displayedVolume + "%";
        }
        updatingPosition = true;
        if (!positionEdited && !position.Focused) position.Text = Math.Floor(state.Position).ToString(CultureInfo.CurrentCulture);
        updatingPosition = false;
        UpdateItems(options, state.Options.Select(fields =>
            String.IsNullOrEmpty(fields[2]) ? fields[1] : fields[1] + " — " + fields[2]), options.SelectedIndex);
        runOption.Enabled = options.Items.Count != 0;
        if (state.Categories != null) {
            updating = true;
            int row = settings.SelectedIndex;
            catalog = state.Categories;
            UpdateItems(categories, catalog.Select(category => category.Name), categories.SelectedIndex);
            UpdateItems(settings, catalog[categories.SelectedIndex].Rows.Select(setting =>
                String.IsNullOrEmpty(setting.Value) ? setting.Name : setting.Name + " — " + setting.Value), row);
            updating = false;
            ShowSetting();
        }
        if (!String.IsNullOrEmpty(state.Feedback)) status.Report(state.Feedback);
        else if (status.Text == "Connecting to QuickMPV.") status.Report("Connected to QuickMPV.");
        if (first && tabs.SelectedTab == playback) open.Focus();
    }

    void Exchange() {
        if (player.HasExited) { Close(); return; }
        ReadVolumeInput();
        if (closing != null && closing.ElapsedMilliseconds >= 500) { Close(); return; }
        // Some automation clients select native list items without sending a
        // WinForms selection event. Keep the dependent controls in sync.
        if (catalog != null) {
            if (displayedCategory != categories.SelectedIndex) ShowCategory();
            else if (displayedRow != settings.SelectedIndex) ShowSetting();
            Setting current = CurrentSetting;
            apply.Enabled = current != null && (current.Action || values.SelectedIndex >= 0);
        }
        try {
            if (waiting && File.Exists(response)) {
                string reply = File.ReadAllText(response, Encoding.UTF8);
                File.Delete(response);
                waiting = false;
                volumeInFlight = false;
                Display(json.Deserialize<Snapshot>(reply));
            }
            if (closing != null && !pendingVolume.HasValue && !volumeInFlight) { Close(); return; }
            if (waiting) {
                if (poll.ElapsedMilliseconds > 5000) status.Report("The player is not responding. Close and reopen Accessible Controls.");
                return;
            }
            if (pending.Count == 0 && !pendingVolume.HasValue && poll.ElapsedMilliseconds < 650) return;
            bool sendVolume = pendingVolume.HasValue;
            object next;
            if (sendVolume) next = new { kind = "playback", id = "volume", value = pendingVolume.Value };
            else next = pending.Count > 0 ? pending.Dequeue() : new { kind = "snapshot" };
            string outgoing = json.Serialize(next);
            if (Encoding.UTF8.GetByteCount(outgoing) > 65536) {
                status.Report("The selection is too large. Open fewer files at a time.");
                return;
            }
            string temporary = request + ".tmp";
            File.WriteAllText(temporary, outgoing, new UTF8Encoding(false));
            File.Move(temporary, request);
            if (sendVolume) pendingVolume = null;
            volumeInFlight = sendVolume;
            waiting = true;
            poll.Restart();
        } catch (IOException) {
            status.Report("Could not communicate with QuickMPV. Close and reopen Accessible Controls.");
        } catch (InvalidOperationException) {
            status.Report("Could not read the player controls.");
        }
    }
}
