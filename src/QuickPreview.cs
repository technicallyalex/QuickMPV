using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed class QuickPreview : Form {
    [DllImport("user32.dll")]
    static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    static extern bool IsChild(IntPtr parent, IntPtr window);

    [DllImport("user32.dll")]
    static extern IntPtr GetCapture();

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    sealed class PlayerButton : Button {
        readonly PlayerPalette palette;

        internal PlayerButton(string name, PlayerPalette palette, Action action) {
            this.palette = palette;
            Text = name;
            FlatStyle = FlatStyle.Flat;
            BackColor = palette.Panel;
            ForeColor = palette.Text;
            SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
            Click += delegate { action(); };
        }

        protected override void OnPaint(PaintEventArgs e) {
            bool hover = Enabled && ClientRectangle.Contains(PointToClient(MousePosition));
            bool pressed = hover && Capture && (MouseButtons & MouseButtons.Left) != 0;
            e.Graphics.Clear(palette.Panel);
            if (hover) {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = OverlayOutline(this, 2, 12))
                using (var fill = new SolidBrush(pressed ? palette.Selected : palette.Hover))
                    if (path != null) e.Graphics.FillPath(fill, path);
            }
            var mark = Enabled ? palette.Text : palette.Track;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var state = e.Graphics.Save();
            e.Graphics.TranslateTransform(Width/2f, Height/2f);
            float scale = Math.Max(.9f, Math.Min(1.8f, Font.Height / 20f));
            e.Graphics.ScaleTransform(scale,scale);
            using (var brush = new SolidBrush(mark))
            using (var pen = new Pen(mark, 1.7f)) {
                switch (Text) {
                    case "Play":
                        e.Graphics.FillPolygon(brush, new[] { new Point(-6,-8), new Point(8,0), new Point(-6,8) });
                        break;
                    case "Pause":
                        e.Graphics.FillRectangle(brush,-7,-8,4,16); e.Graphics.FillRectangle(brush,3,-8,4,16);
                        break;
                    case "Mute":
                    case "Unmute":
                        e.Graphics.FillPolygon(brush,new[] { new Point(-10,-3), new Point(-6,-3), new Point(-1,-8),
                            new Point(-1,8), new Point(-6,3), new Point(-10,3) });
                        if (Text=="Unmute") {
                            e.Graphics.DrawLine(pen,3,-4,10,4); e.Graphics.DrawLine(pen,3,4,10,-4);
                        } else e.Graphics.DrawArc(pen,-2,-7,13,14,-55,110);
                        break;
                    case "Minimize": e.Graphics.DrawLine(pen,-6,4,6,4); break;
                    case "Maximize": e.Graphics.DrawRectangle(pen,-6,-6,12,12); break;
                    case "Restore":
                        e.Graphics.DrawLines(pen,new[] {new Point(-2,-4),new Point(-2,-7),new Point(7,-7),new Point(7,2),new Point(4,2)});
                        e.Graphics.DrawRectangle(pen,-6,-3,9,9);
                        break;
                    case "Close":
                        e.Graphics.DrawLine(pen,-5,-5,5,5); e.Graphics.DrawLine(pen,-5,5,5,-5);
                        break;
                }
            }
            e.Graphics.Restore(state);
            if (Focused && ShowFocusCues) {
                using (var pen = new Pen(palette.Accent))
                    e.Graphics.DrawRectangle(pen,2,2,Width-5,Height-5);
            }
        }
    }

    sealed class PreviewCaption : Panel {
        [DllImport("user32.dll")]
        static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wparam, IntPtr lparam);

        readonly Form owner;
        readonly PlayerPalette palette;
        readonly string filename;
        readonly Button minimize, maximize;

        internal PreviewCaption(Form owner, PlayerPalette palette, string filename) {
            this.owner=owner;
            this.palette=palette;
            this.filename=filename;
            Height = Math.Max(30, owner.Font.Height + 10);
            BackColor = palette.Panel;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            minimize = new PlayerButton("Minimize", palette, delegate { owner.WindowState=FormWindowState.Minimized; });
            maximize = new PlayerButton("Maximize", palette, ToggleMaximize);
            minimize.TabStop = maximize.TabStop = false;
            Controls.AddRange(new Control[] { minimize,maximize });
            SizeChanged += delegate { ShapeOverlay(this); };
            owner.SizeChanged += delegate {
                maximize.Text = owner.WindowState == FormWindowState.Maximized ? "Restore" : "Maximize";
            };
        }

        protected override void OnLayout(LayoutEventArgs e) {
            base.OnLayout(e);
            if (maximize == null) return;
            int width = Height;
            maximize.SetBounds(Width-width-3,2,width,Height-4);
            minimize.SetBounds(maximize.Left-width,2,width,Height-4);
        }

        protected override void OnPaint(PaintEventArgs e) {
            e.Graphics.Clear(palette.Panel);
            TextRenderer.DrawText(e.Graphics,filename,Font,new Rectangle(13,0,Math.Max(0,minimize.Left-22),Height),
                palette.Text,TextFormatFlags.VerticalCenter | TextFormatFlags.PathEllipsis |
                    TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        void ToggleMaximize() {
            owner.WindowState = owner.WindowState==FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        }

        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (e.Clicks > 1) { ToggleMaximize(); return; }
            Point screen = PointToScreen(e.Location);
            ReleaseCapture();
            SendMessage(owner.Handle,0x00A1,(IntPtr)2,(IntPtr)((screen.X & 0xFFFF) | (screen.Y << 16)));
        }
    }

    sealed class VideoHost : Panel {
        protected override CreateParams CreateParams {
            get {
                var parameters = base.CreateParams;
                const int clipSiblings = 0x04000000;
                parameters.Style |= clipSiblings;
                return parameters;
            }
        }
    }

    sealed class PreviewTimeline : TrackBar {
        readonly PlayerPalette palette;
        int Inset { get { return Math.Max(8, Font.Height / 2); } }

        internal PreviewTimeline(PlayerPalette palette) {
            this.palette = palette;
            if (!SystemInformation.HighContrast)
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaint(PaintEventArgs e) {
            if (SystemInformation.HighContrast) { base.OnPaint(e); return; }
            e.Graphics.Clear(BackColor);
            int width = Math.Max(1, Width - Inset * 2);
            int y = Height / 2;
            int position = Inset + (int)Math.Round(width * (Value / (double)Maximum));
            var accent = palette.Accent;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var background = new Pen(palette.Track, 3))
            using (var played = new Pen(accent, 3))
            using (var knob = new SolidBrush(palette.Text)) {
                background.StartCap = background.EndCap = played.StartCap = played.EndCap = LineCap.Round;
                e.Graphics.DrawLine(background, Inset, y, Inset + width, y);
                if (Enabled) {
                    if (position > Inset) e.Graphics.DrawLine(played, Inset, y, position, y);
                    e.Graphics.FillEllipse(knob, position - 6, y - 6, 12, 12);
                }
            }
            if (Focused) {
                using (var focus = new Pen(accent))
                    e.Graphics.DrawRectangle(focus, 0, 2, Width - 1, Height - 5);
            }
        }

        protected override void WndProc(ref Message message) {
            // Keep the native trackbar's keyboard and accessibility behavior.
            if (!SystemInformation.HighContrast && Enabled) {
                switch (message.Msg) {
                    case 0x0201: // WM_LBUTTONDOWN
                        Focus();
                        Capture = true;
                        goto case 0x0200;
                    case 0x0200: // WM_MOUSEMOVE
                        if (!Capture) break;
                        int x = unchecked((short)message.LParam.ToInt64());
                        double fraction = (x - Inset) / (double)Math.Max(1, Width - Inset * 2);
                        Value = (int)Math.Round(Maximum * Math.Max(0, Math.Min(1, fraction)));
                        return;
                    case 0x0202: // WM_LBUTTONUP
                        Capture = false;
                        return;
                }
            }
            base.WndProc(ref message);
        }

        protected override void OnValueChanged(EventArgs e) { base.OnValueChanged(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }

    public sealed class PreviewState {
        public bool Ready { get; set; }
        public bool Paused { get; set; }
        public bool Muted { get; set; }
        public bool Seeking { get; set; }
        public bool Seekable { get; set; }
        public double Duration { get; set; }
        public double Position { get; set; }
        public double Aspect { get; set; }
        public int Ack { get; set; }
    }

    readonly string root, file;
    internal string MediaPath { get { return file; } }
    readonly Font ownerFont;
    readonly PlayerPalette palette;
    readonly Panel video = new VideoHost { Dock = DockStyle.Fill, BackColor = Color.Black, Margin = Padding.Empty };
    readonly TableLayoutPanel controls = new TableLayoutPanel {
        ColumnCount = 3, RowCount = 2, Padding = new Padding(10, 4, 10, 4), Margin = Padding.Empty
    };
    readonly Button transport, muteButton, closeButton;
    readonly PreviewCaption caption;
    readonly Label status = new Label { Text = "Opening preview…", TextAlign = ContentAlignment.MiddleCenter };
    readonly Panel seekRow = new Panel { Dock = DockStyle.Fill, Margin = new Padding(8, 0, 8, 0) };
    readonly Label seekTime = new Label {
        Text = "0:00 / —", TextAlign = ContentAlignment.MiddleRight, UseMnemonic = false
    };
    readonly TrackBar timeline;
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    readonly Timer timer = new Timer { Interval = 75 };
    readonly Stopwatch opening = new Stopwatch();
    Process renderer;
    string session;
    bool toggle, updating, muted, rendererStopped, keyboardChrome, fittedVideo;
    Point lastPointer;
    bool? muteRequest;
    int lastPosition, sentSeek, sentMute, sequence;
    int? seek;
    double duration;

    internal QuickPreview(string root, string file, bool muted) : this(root,file,muted,null) { }

    internal QuickPreview(string root, string file, bool muted, string theme) {
        this.root = root; this.file = file; this.muted = muted;
        string filename = Path.GetFileName(file);
        Text = filename + " — Quick Preview";
        Icon = Icon.ExtractAssociatedIcon(typeof(QuickPreview).Assembly.Location);
        Font = ownerFont = new Font("Segoe UI", 11f);
        palette = PlayerPalette.Load(root, theme);
        Opacity = 0;
        bool contrast = SystemInformation.HighContrast;
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = contrast ? FormBorderStyle.SizableToolWindow : FormBorderStyle.Sizable;
        ClientSize = new Size(730, 460);
        MinimumSize = new Size(Font.Height * 11, Font.Height * 8);
        ShowInTaskbar = false;
        Action play = delegate { toggle = !toggle; };
        transport = contrast ? MediaBrowser.ActionButton("Pause", play, true) : new PlayerButton("Pause", palette, play);
        muteButton = contrast ? MediaBrowser.ActionButton("Mute", ToggleMute) : new PlayerButton("Mute", palette, ToggleMute);
        timeline = new PreviewTimeline(palette) {
            AccessibleName = "Preview position", Minimum = 0, Maximum = 1000, SmallChange = 10, LargeChange = 50,
            TickStyle = TickStyle.None, AutoSize = false, Enabled = false
        };
        transport.Anchor = AnchorStyles.None;
        muteButton.Anchor = AnchorStyles.Left;
        transport.Enabled = muteButton.Enabled = false;
        transport.AutoSize = muteButton.AutoSize = false;
        transport.Width = contrast ? TextRenderer.MeasureText("Pause", Font).Width + 24 : Math.Max(44, Font.Height * 2);
        muteButton.Width = contrast ? TextRenderer.MeasureText("Unmute", Font).Width + 24 : transport.Width;
        transport.Margin = muteButton.Margin = Padding.Empty;
        UpdateMute(muted);
        if (!contrast) {
            timeline.BackColor = controls.BackColor = palette.Panel;
            seekTime.ForeColor = palette.Muted;
            status.BackColor = video.BackColor;
            status.ForeColor = palette.Text;
            controls.SizeChanged += delegate { ShapeOverlay(controls); };
            controls.Paint += delegate(object sender, PaintEventArgs e) {
                using (var path = OverlayOutline(controls, 1))
                using (var pen = new Pen(palette.Line)) {
                    if (path == null) return;
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    e.Graphics.DrawPath(pen, path);
                }
            };
        }
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, transport.Width));
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        controls.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        controls.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        transport.TabIndex = 0;
        muteButton.TabIndex = 1;
        seekRow.TabIndex = 2;
        controls.Controls.Add(transport, 1, 0);
        controls.Controls.Add(muteButton, 0, 0);
        seekRow.Controls.Add(timeline);
        seekRow.Controls.Add(seekTime);
        controls.Controls.Add(seekRow, 0, 1);
        controls.SetColumnSpan(seekRow, 3);
        seekRow.SizeChanged += delegate { PositionSeekRow(); };
        Controls.Add(video);
        if (!contrast) {
            caption = new PreviewCaption(this,palette,filename);
            caption.Visible = false;
            Controls.Add(caption);
            closeButton = new PlayerButton("Close", palette, Close) {
                AccessibleName = "Close preview", TabStop = false, Visible = false
            };
            closeButton.SizeChanged += delegate { ShapeOverlay(closeButton); };
            Controls.Add(closeButton);
        }
        Controls.Add(status);
        Controls.Add(controls);
        status.BringToFront();
        controls.BringToFront();
        if (closeButton != null) closeButton.BringToFront();
        controls.Visible = contrast;
        timeline.ValueChanged += delegate { if (!updating) ReadSeek(); };
        timer.Tick += delegate {
            UpdateChrome();
            if (renderer != null && !rendererStopped) Exchange();
        };
        LocationChanged += delegate { PositionControls(); };
        ClientSizeChanged += delegate { PositionControls(); };
        video.SizeChanged += delegate { PositionControls(); };
        Deactivate += delegate { keyboardChrome = false; };
        Shown += delegate {
            PositionControls();
            MediaBrowser.ApplyCaption(Handle, palette);
            if (caption != null) {
                const int borderColor = 34;
                int noBorder = unchecked((int)0xFFFFFFFE);
                DwmSetWindowAttribute(Handle, borderColor, ref noBorder, sizeof(int));
            }
            UpdateChrome();
            opening.Start();
            Start();
            timer.Start();
        };
    }

    protected override void WndProc(ref Message message) {
        const int calculateClient = 0x0083, hitTest = 0x0084;
        if (!SystemInformation.HighContrast && WindowState != FormWindowState.Maximized) {
            if (message.Msg == calculateClient) {
                // Extend video to the window bounds while retaining the native sizing style.
                message.Result = IntPtr.Zero;
                return;
            }
            if (message.Msg == hitTest) {
                long coordinates = message.LParam.ToInt64();
                var point = PointToClient(new Point(unchecked((short)coordinates), unchecked((short)(coordinates >> 16))));
                int grip = Math.Max(5, Font.Height / 3);
                bool left = point.X < grip, right = point.X >= ClientSize.Width - grip;
                bool top = point.Y < grip, bottom = point.Y >= ClientSize.Height - grip;
                int edge = top ? (left ? 13 : right ? 14 : 12) :
                    bottom ? (left ? 16 : right ? 17 : 15) : left ? 10 : right ? 11 : 0;
                if (edge != 0) {
                    message.Result = (IntPtr)edge;
                    return;
                }
            }
        }
        base.WndProc(ref message);
    }

    void UpdateChrome() {
        if (caption == null || !IsHandleCreated || !Visible) return;
        Point pointer = MousePosition;
        IntPtr window = WindowFromPoint(pointer);
        bool over = window == Handle || (window != IntPtr.Zero && IsChild(Handle, window));
        IntPtr capture = GetCapture();
        ApplyChromeVisibility(pointer, over, capture == Handle || (capture != IntPtr.Zero && IsChild(Handle,capture)));
    }

    void ApplyChromeVisibility(Point pointer, bool over, bool capturing) {
        if (over && pointer != lastPointer) keyboardChrome = false;
        lastPointer = pointer;
        SetChromeVisible(over || keyboardChrome || capturing);
    }

    void SetChromeVisible(bool visible) {
        if (caption == null) return;
        if (caption.Visible != visible) caption.Visible = visible;
        if (controls.Visible != visible) controls.Visible = visible;
        if (closeButton.Visible != visible) closeButton.Visible = visible;
    }

    protected override CreateParams CreateParams {
        get {
            var parameters = base.CreateParams;
            if (!SystemInformation.HighContrast) {
                const int caption = 0x00C00000;
                parameters.Style &= ~caption;
            }
            return parameters;
        }
    }

    void PositionControls() {
        var display = Screen.FromControl(this).Bounds;
        double resolution = Math.Sqrt(Math.Min(display.Width / 1920d, display.Height / 1080d));
        int inset = Math.Max(10, Font.Height - 2);
        double scale = Math.Max(.92, Math.Min(1.35, resolution));
        int width = Math.Max(1, Math.Min((int)Math.Round(500 * scale * Font.Height / 20d), ClientSize.Width - 2 * inset));
        int buttonHeight = Math.Max(Font.Height + 10, (int)Math.Round(36 * scale));
        int seekHeight = Math.Max(18, Font.Height);
        int available = width - controls.Padding.Horizontal - seekRow.Margin.Horizontal;
        int height = buttonHeight + seekHeight + controls.Padding.Vertical +
            (StackSeekTime(available) ? seekTime.Font.Height : 0);
        var bounds = new Rectangle((ClientSize.Width - width) / 2,
            Math.Max(0, ClientSize.Height - height - inset), width, height);
        if (controls.Bounds != bounds || timeline.Height != seekHeight) {
            controls.SuspendLayout();
            controls.Bounds = bounds;
            controls.RowStyles[0].Height = buttonHeight;
            transport.Height = muteButton.Height = buttonHeight;
            timeline.Height = seekHeight;
            controls.ResumeLayout(true);
        }
        PositionSeekRow();
        if (caption != null) {
            int buttonWidth = caption.Height + 6;
            closeButton.SetBounds(ClientSize.Width - inset - buttonWidth, inset, buttonWidth, caption.Height);
            var header = new Rectangle(inset, inset, Math.Max(1, closeButton.Left - inset * 2), caption.Height);
            if (caption.Bounds != header) caption.Bounds = header;
        }
        var statusBounds = new Rectangle(0, video.Top + Math.Max(0, (video.Height - Font.Height * 2) / 2),
            video.Width, Font.Height * 2);
        if (status.Bounds != statusBounds) status.Bounds = statusBounds;
    }

    int SeekTimeWidth() {
        // Reserve enough room for both clocks so the seek target stays put during playback.
        string sample = duration < 3600 ? "00:00 / 00:00" :
            Clock(duration) + " / " + Clock(duration);
        return Math.Max(TextRenderer.MeasureText(sample, seekTime.Font).Width,
            seekTime.GetPreferredSize(Size.Empty).Width);
    }

    bool StackSeekTime(int width) {
        return width - SeekTimeWidth() - 8 < Font.Height * 5;
    }

    void PositionSeekRow() {
        int width = seekRow.ClientSize.Width;
        int timeWidth = Math.Min(width, SeekTimeWidth());
        bool stacked = StackSeekTime(width);
        timeline.Width = stacked ? width : Math.Max(1, width - timeWidth - 8);
        seekTime.SetBounds(width - timeWidth, stacked ? timeline.Height : 0,
            timeWidth, stacked ? seekTime.Font.Height : timeline.Height);
    }

    static void ShapeOverlay(Control overlay) {
        using (var path = OverlayOutline(overlay, 0)) {
            if (path == null) return;
            var previous = overlay.Region;
            overlay.Region = new Region(path);
            if (previous != null) previous.Dispose();
        }
    }

    static GraphicsPath OverlayOutline(Control overlay, int inset, int maxDiameter = 18) {
        int diameter = Math.Min(maxDiameter, Math.Min(overlay.Width, overlay.Height) - 2 * inset);
        if (diameter < 2) return null;
        var path = new GraphicsPath();
        int right = overlay.Width - diameter - inset, bottom = overlay.Height - diameter - inset;
        path.AddArc(inset, inset, diameter, diameter, 180, 90);
        path.AddArc(right, inset, diameter, diameter, 270, 90);
        path.AddArc(right, bottom, diameter, diameter, 0, 90);
        path.AddArc(inset, bottom, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    void FitVideo(double aspect) {
        if (fittedVideo || aspect <= 0 || Double.IsNaN(aspect) || Double.IsInfinity(aspect) ||
            WindowState != FormWindowState.Normal) return;
        fittedVideo = true;
        var work = Screen.FromControl(this).WorkingArea;
        var frame = Size - ClientSize;
        var target = MediaBrowser.FitToWorkspace(work, .49, aspect < 1 ? .68 : .50, 860, 540);
        double width = Math.Min(target.Width - frame.Width, (target.Height - frame.Height) * aspect);
        int x = Left + Width / 2, y = Top + Height / 2;
        Size = new Size(Math.Max(1, (int)Math.Round(width)) + frame.Width,
            Math.Max(1, (int)Math.Round(width / aspect)) + frame.Height);
        Location = new Point(Math.Max(work.Left, Math.Min(work.Right - Width, x - Width / 2)),
            Math.Max(work.Top, Math.Min(work.Bottom - Height, y - Height / 2)));
    }

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr window, out NativeBounds bounds);

    [StructLayout(LayoutKind.Sequential)]
    struct NativeBounds {
        internal int Left, Top, Right, Bottom;
    }

    internal void ShowOver(IWin32Window owner) {
        var screen = Screen.FromHandle(owner.Handle).WorkingArea;
        NativeBounds bounds;
        var parent = GetWindowRect(owner.Handle, out bounds)
            ? Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom) : screen;
        Size = MediaBrowser.FitToWorkspace(screen, .49, .50, 860, 540);
        Location = new Point(
            Math.Max(screen.Left, Math.Min(screen.Right - Width, parent.Left + (parent.Width - Width) / 2)),
            Math.Max(screen.Top, Math.Min(screen.Bottom - Height, parent.Top + (parent.Height - Height) / 2)));
        Show(owner);
    }

    protected override bool ProcessCmdKey(ref Message message, Keys key) {
        if (key == Keys.Escape) { Close(); return true; }
        if (key == Keys.Space && transport.Enabled && !muteButton.Focused) { toggle = !toggle; return true; }
        if (key == Keys.M && muteButton.Enabled) { ToggleMute(); return true; }
        return base.ProcessCmdKey(ref message,key);
    }

    protected override bool ProcessDialogKey(Keys key) {
        if (caption != null && (key & Keys.KeyCode) == Keys.Tab) {
            keyboardChrome = true;
            SetChromeVisible(true);
        }
        return base.ProcessDialogKey(key);
    }

    void Start() {
        try {
            session = Launcher.CreatePrivateDirectory();
            uint host = unchecked((uint)video.Handle.ToInt64());
            string script = Path.Combine(root,"portable_config","quick-preview.lua");
            var start = new ProcessStartInfo(Path.Combine(root,"mpv.exe"),
                "--no-config --no-terminal --idle=no --keep-open=yes --no-input-vo-keyboard --input-cursor=no " +
                "--osc=no --no-media-controls --keepaspect=yes --vo=gpu --gpu-context=win --hwdec=auto-safe --wid=" + host +
                " --script=" + Launcher.Quote(script) + CacheStorage.PreparePlayerArguments() +
                (muted ? " --mute=yes" : "") + " -- " + Launcher.Quote(file)) {
                WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true
            };
            start.EnvironmentVariables["QUICKMPV_PREVIEW_SESSION"] = session;
            renderer = Process.Start(start);
        } catch (SystemException error) {
            status.Text = "Could not start preview.";
            Opacity = 1;
            Debug.WriteLine(error.Message);
        }
    }

    void ReadSeek() {
        if (!timeline.Enabled || timeline.Value == lastPosition) return;
        lastPosition = timeline.Value;
        seek = lastPosition;
        ShowTime(duration*lastPosition/timeline.Maximum);
    }

    void ShowTime(double seconds) {
        string position = Clock(seconds) + " / " + (duration > 0 ? Clock(duration) : "—");
        if (seekTime.Text != position) seekTime.Text = position;
        if (timeline.AccessibleDescription != position) timeline.AccessibleDescription = position;
    }

    static string Clock(double seconds) {
        var value = TimeSpan.FromSeconds(Math.Max(0,seconds));
        return value.TotalHours >= 1
            ? ((long)value.TotalHours).ToString() + value.ToString(@"\:mm\:ss")
            : value.ToString(@"m\:ss");
    }

    void ToggleMute() {
        muteRequest = !muted;
        UpdateMute(muteRequest.Value);
    }

    void UpdateMute(bool value) {
        muted = value;
        muteButton.Text = muted ? "Unmute" : "Mute";
    }

    void Exchange() {
        if (renderer.HasExited) {
            rendererStopped = true;
            transport.Enabled = timeline.Enabled = muteButton.Enabled = false;
            status.Text = "Preview stopped";
            status.Visible = true;
            Opacity = 1;
            return;
        }
        if (Opacity == 0 && opening.ElapsedMilliseconds >= 2500) Opacity = 1;
        ReadSeek();
        string request = Path.Combine(session,"command.json");
        string response = Path.Combine(session,"state.json");
        try {
            if (File.Exists(response)) {
                string raw = File.ReadAllText(response);
                File.Delete(response);
                var state = json.Deserialize<PreviewState>(raw);
                if (!state.Ready) return;
                FitVideo(state.Aspect);
                if (duration != state.Duration) {
                    duration = state.Duration;
                    PositionControls();
                }
                status.Visible = false;
                if (Opacity == 0) Opacity = 1;
                transport.Enabled = muteButton.Enabled = true;
                transport.Text = state.Paused ? "Play" : "Pause";
                if (!muteRequest.HasValue && state.Ack >= sentMute) UpdateMute(state.Muted);
                timeline.Enabled = state.Seekable && duration > 0;
                if (timeline.Enabled && !timeline.Capture && !seek.HasValue && state.Ack >= sentSeek && !state.Seeking) {
                    updating = true;
                    lastPosition = (int)Math.Max(0,Math.Min(timeline.Maximum,Math.Round(state.Position/duration*timeline.Maximum)));
                    timeline.Value = lastPosition;
                    updating = false;
                    ShowTime(state.Position);
                } else if (!timeline.Enabled) ShowTime(state.Position);
            }
            if ((toggle || seek.HasValue || muteRequest.HasValue) && !File.Exists(request)) {
                // Keep only the latest slider position while a seek is pending.
                int id = ++sequence;
                bool hasSeek = seek.HasValue;
                var command = new { id = id, toggle = toggle, seek = hasSeek ? (double?)(seek.Value/10d) : null, mute = muteRequest };
                string temp = request + ".tmp";
                File.WriteAllText(temp,json.Serialize(command),new UTF8Encoding(false));
                File.Move(temp,request);
                if (hasSeek) sentSeek = id;
                if (muteRequest.HasValue) sentMute = id;
                toggle = false;
                seek = null;
                muteRequest = null;
            }
        } catch (IOException error) { Debug.WriteLine(error.Message); }
        catch (InvalidOperationException error) { Debug.WriteLine(error.Message); }
    }

    protected override void Dispose(bool disposing) {
        if (disposing) {
            timer.Dispose();
            var process = renderer;
            string directory = session;
            renderer = null;
            session = null;
            if (process == null) CleanSession(directory);
            else StopRenderer(process, directory);
        }
        base.Dispose(disposing);
        if (disposing) ownerFont.Dispose();
    }

    static void StopRenderer(Process process, string directory) {
        try { if (!process.HasExited) process.Kill(); }
        catch (SystemException error) { Debug.WriteLine(error.Message); }
        // Finish cleanup even if the browser's message loop closes with this preview.
        var cleanup = new System.Threading.Thread(delegate() {
            using (process) {
                try { if (process.WaitForExit(750)) CleanSession(directory); }
                catch (SystemException error) { Debug.WriteLine(error.Message); }
            }
        });
        cleanup.Start();
    }

    static void CleanSession(string directory) {
        if (directory == null) return;
        try {
            foreach (string name in new[] { "command.json", "command.json.tmp", "state.json", "state.json.tmp" })
                File.Delete(Path.Combine(directory, name));
            Directory.Delete(directory);
        } catch (SystemException error) { Debug.WriteLine(error.Message); }
    }
}
