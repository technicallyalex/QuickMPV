using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed class MediaBrowser : Form {
    const string BrowserSession = "QUICKMPV_BROWSER_SESSION";
    const int Poster = 2, FrameCount = 15, ImageLimit = 256, DecoderLimit = 2, CaptionLines = 4;
    const int GalleryPadding = 22;
    const TextFormatFlags GalleryText = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl |
        TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
    static readonly int[] ThumbnailWidths = { 120, 160, 200, 240 };
    readonly PlayerPalette palette;
    static bool Contrast { get { return SystemInformation.HighContrast; } }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wparam, IntPtr lparam);

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wparam, ref Point point);

    internal static void ApplyCaption(IntPtr window, PlayerPalette palette) {
        if (Contrast) return;
        int dark = palette.Background.GetBrightness() < .5f ? 1 : 0;
        if (DwmSetWindowAttribute(window,20,ref dark,sizeof(int)) != 0)
            DwmSetWindowAttribute(window,19,ref dark,sizeof(int));
        const int captionColor = 35, textColor = 36;
        int background = ColorTranslator.ToWin32(palette.Background), foreground = ColorTranslator.ToWin32(palette.Text);
        DwmSetWindowAttribute(window, captionColor, ref background, sizeof(int));
        DwmSetWindowAttribute(window, textColor, ref foreground, sizeof(int));
    }

    static GraphicsPath OutlinePath(Rectangle bounds, int radius) {
        int diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        var result = new GraphicsPath();
        result.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        result.AddArc(bounds.Right-diameter, bounds.Y, diameter, diameter, 270, 90);
        result.AddArc(bounds.Right-diameter, bounds.Bottom-diameter, diameter, diameter, 0, 90);
        result.AddArc(bounds.X, bounds.Bottom-diameter, diameter, diameter, 90, 90);
        result.CloseFigure();
        return result;
    }

    sealed class BrowserButton : Button {
        readonly bool primary;
        readonly PlayerPalette palette;
        internal BrowserButton(bool primary, PlayerPalette palette) { this.primary = primary; this.palette = palette; }
        protected override void OnPaint(PaintEventArgs e) {
            if (Contrast || palette == null) { base.OnPaint(e); return; }
            if (Width <= 1 || Height <= 1) return;
            e.Graphics.Clear(Parent == null ? BackColor : Parent.BackColor);
            bool hover = ClientRectangle.Contains(PointToClient(MousePosition));
            bool pressed = Capture && hover && (MouseButtons & MouseButtons.Left) != 0;
            Color fill = !Enabled ? palette.Background : pressed ? palette.Selected : primary ?
                (hover ? palette.AccentHover : palette.Accent) : hover ? palette.Hover : palette.Panel;
            Color text = !Enabled ? palette.Muted : primary && !pressed ? palette.OnAccent : palette.Text;
            var box = new Rectangle(0, 0, Width-1, Height-1);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var shape = OutlinePath(box, 6))
            using (var brush = new SolidBrush(fill))
            using (var stroke = new Pen(Focused ? text : primary && Enabled ? fill : palette.Line)) {
                e.Graphics.FillPath(brush, shape);
                e.Graphics.DrawPath(stroke, shape);
            }
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    sealed class BrowserChoice : ComboBox {
        readonly PlayerPalette palette;
        internal BrowserChoice(PlayerPalette palette) { this.palette = palette; }
        protected override void WndProc(ref Message message) {
            base.WndProc(ref message);
            if (message.Msg != 0x000F || Contrast || Width < 28 || Height < 8) return;
            using (var graphics = CreateGraphics())
            using (var brush = new SolidBrush(palette.Background))
            using (var border = new Pen(Focused ? palette.Accent : palette.Line))
            using (var arrow = new Pen(palette.Muted, 1.4f)) {
                graphics.FillRectangle(brush, ClientRectangle);
                graphics.DrawRectangle(border, 0, 0, Width-1, Height-1);
                TextRenderer.DrawText(graphics, Text, Font, new Rectangle(8, 0, Width-33, Height), Enabled ? palette.Text : palette.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                int x = Width-13, y = Height/2;
                graphics.DrawLines(arrow,new[] { new Point(x-4,y-2), new Point(x,y+2), new Point(x+4,y-2) });
            }
        }
    }

    sealed class GalleryList : ListView {
        internal Func<Point, ListViewItem> FindGalleryTile;
        internal Action<int> ScaleGallery;
        int zoomWheelDelta;

        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            const int doubleBuffer = 0x00010000, setExtendedStyle = 0x1036;
            SendMessage(Handle, setExtendedStyle, (IntPtr)doubleBuffer, (IntPtr)doubleBuffer);
        }

        protected override void WndProc(ref Message message) {
            int kind = message.Msg;
            if (kind == 0x020A && View == View.LargeIcon && ScaleGallery != null &&
                (message.WParam.ToInt64() & 0x0008) != 0) {
                zoomWheelDelta += unchecked((short)(message.WParam.ToInt64() >> 16));
                int steps = zoomWheelDelta / 120;
                zoomWheelDelta %= 120;
                if (steps != 0) ScaleGallery(steps);
                message.Result = IntPtr.Zero;
                return;
            }
            if (View == View.LargeIcon && FindGalleryTile != null &&
                (kind == 0x0201 || kind == 0x0202 || kind == 0x0203)) {
                long packed = message.LParam.ToInt64();
                var cursor = new Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
                if (ClientRectangle.Contains(cursor)) {
                    var tile = FindGalleryTile(cursor);
                    if (tile != null && tile != GetItemAt(cursor.X, cursor.Y)) {
                        var icon = tile.GetBounds(ItemBoundsPortion.Icon);
                        int x = icon.Left + icon.Width / 2, y = icon.Top + icon.Height / 2;
                        message.LParam = (IntPtr)((x & 0xFFFF) | (y << 16));
                    }
                }
            }
            base.WndProc(ref message);
        }
    }

    sealed class Media {
        internal readonly string Path, Name, Kind, RelativePath;
        internal readonly string ThumbnailIdentity;
        internal readonly bool IsVideo;
        internal readonly long Size;
        internal readonly DateTime Modified;
        internal Media(string path, string relativePath, long size, DateTime modifiedUtc, bool video) {
            Path = path;
            Name = System.IO.Path.GetFileName(path);
            Kind = System.IO.Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
            RelativePath = relativePath;
            IsVideo = video;
            Size = size;
            Modified = modifiedUtc.ToLocalTime();
            ThumbnailIdentity = Path + "|" + Size.ToString(CultureInfo.InvariantCulture) + "|" +
                modifiedUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        }
        public override string ToString() { return Name; }
    }

    readonly string root, engine, scratch;
    readonly string preferencesFile;
    readonly string playerTheme;
    readonly TextBox path = new TextBox { AccessibleName = "Media folder", Dock = DockStyle.Fill };
    readonly TextBox search = new TextBox { AccessibleName = "Filter media by name", Width = 170 };
    readonly ComboBox sorting;
    readonly ComboBox view;
    readonly ComboBox thumbnailSize;
    readonly CheckBox separate = new CheckBox {
        Text = "Separate windows", AutoSize = true, AccessibleDescription = "Open each selected file in its own player window."
    };
    readonly CheckBox rememberFolder = new CheckBox {
        Text = "Remember last folder", Checked = true, AutoSize = true, Margin = new Padding(0, 10, 6, 0),
        AccessibleDescription = "Reopen the last folder next time. Clearing this option forgets the saved folder immediately."
    };
    readonly CheckBox includeSubfolders = new CheckBox {
        Text = "Include subfolders", AutoSize = true, Margin = new Padding(0, 10, 12, 0),
        AccessibleDescription = "Show media from the current folder and the folders inside it."
    };
    readonly CheckBox muted = new CheckBox { Text = "Mute preview", Checked = true, AutoSize = true };
    readonly GalleryList files = new GalleryList {
        AccessibleName = "Media files", Dock = DockStyle.Fill, FullRowSelect = true, AutoArrange = false,
        HideSelection = false, MultiSelect = true, ShowItemToolTips = true
    };
    readonly ListBox queue = new ListBox { AccessibleName = "Playback queue", Dock = DockStyle.Fill, IntegralHeight = false };
    readonly List<BrowserScrollChrome> scrollChrome = new List<BrowserScrollChrome>();
    QuickPreview quickWindow;
    readonly Label folderStatus = Caption("Choose a folder to browse");
    readonly TextBox previewTitle = new TextBox {
        AccessibleName = "Preview filename", Text = "Preview", ReadOnly = true, Multiline = true,
        WordWrap = true, BorderStyle = BorderStyle.None, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4)
    };
    readonly ToolTip filenameTip = new ToolTip { AutoPopDelay = 12000 };
    readonly Label previewStatus = Caption("Hover across a gallery thumbnail to scrub");
    readonly Label emptyTitle = Caption("Choose a folder to get started");
    readonly Label selectionStatus = Caption("");
    readonly Label emptyQueue = new Label { Text = "Add files from the library", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
    readonly Label emptyPreview = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
    readonly Panel emptyLibrary = new Panel { Dock = DockStyle.Fill };
    readonly Panel canvas = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 5, 0, 6) };
    readonly PictureBox still = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom };
    readonly System.Windows.Forms.Timer gallery = new System.Windows.Forms.Timer { Interval = 100 };
    readonly System.Windows.Forms.Timer filtering = new System.Windows.Forms.Timer { Interval = 140 };
    readonly ImageList images = new ImageList { ImageSize = new Size(160, 90), ColorDepth = ColorDepth.Depth32Bit };
    Size galleryCell = new Size(202, 117);
    int galleryColumns = 1, galleryFontHeight;
    int[] galleryTileHeights = new int[0], galleryRowTops = new int[0];
    readonly Dictionary<string, int> galleryCaptionHeights = new Dictionary<string, int>();
    bool arrangingGallery;
    readonly Dictionary<string, Bitmap> frames = new Dictionary<string, Bitmap>();
    readonly LinkedList<string> frameRecency = new LinkedList<string>();
    readonly Dictionary<string, LinkedListNode<string>> frameNodes = new Dictionary<string, LinkedListNode<string>>();
    readonly BrowserThumbnailCache thumbnailCache = new BrowserThumbnailCache();
    readonly HashSet<string> pendingFrames = new HashSet<string>();
    readonly HashSet<string> missingFrames = new HashSet<string>();
    NativeBrowserIndex libraryIndex;
    List<Media> library = new List<Media>();
    int[] visibleIndices = new int[0];
    CancellationTokenSource folderScan;
    string scanningFolder;
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    readonly Dictionary<string, ListViewItem> visibleItems = new Dictionary<string, ListViewItem>(StringComparer.Ordinal);
    Button playButton, queueButton, previewButton, quickPreview, selectAll, selectNone, playQueue, remove, moveUp, moveDown;
    Process player, preview;
    string playerSession, folder;
    Media hovered, previewMedia, stillMedia;
    Bitmap scrubFrame;
    Bitmap inspectorFrame;
    string inspectorFrameKey, requestedInspectorKey, failedInspectorKey;
    long inspectorRequestTime;
    bool loadingInspectorFrame;
    int hoverBucket, serial, decoderId;
    bool rebuilding, closing, storageCleaned;

    internal MediaBrowser(string root, string initialFolder) : this(root, initialFolder, null) { }

    internal MediaBrowser(string root, string initialFolder, string theme) {
        this.root = root;
        engine = Path.Combine(root, "mpv.exe");
        preferencesFile = Path.Combine(root, "portable_config", "browser-settings.txt");
        palette = PlayerPalette.Load(root, theme);
        sorting = Choice("Sort files", "Name", "Newest first", "Largest first", "Media type");
        view = Choice("View mode", "Gallery", "Details", "List");
        thumbnailSize = Choice("Gallery thumbnail size", "Small", "Medium", "Large", "Extra large");
        playerTheme = palette.Id;
        scratch = Launcher.CreatePrivateDirectory();
        Text = "QuickMPV Media Browser";
        Icon = Icon.ExtractAssociatedIcon(typeof(MediaBrowser).Assembly.Location);
        Font = new Font("Segoe UI", 11f);
        AutoScaleMode = AutoScaleMode.Font;
        thumbnailSize.SelectedIndex = 1;
        StartPosition = FormStartPosition.Manual;
        ClientSize = new Size(1090, 680);
        BackColor = SystemInformation.HighContrast ? SystemColors.Window : palette.Background;
        ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : palette.Text;
        canvas.BackColor = Contrast ? SystemColors.Window : palette.Background;
        Build();
        LoadPreferences();
        if (!String.IsNullOrWhiteSpace(initialFolder)) path.Text = initialFolder;
        Shown += delegate {
            ApplyCaption(Handle, palette);
            if (Directory.Exists(path.Text)) LoadFolder(path.Text);
            gallery.Start();
        };
    }

    static Label Caption(string text) {
        return new Label { Text = text, AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 5, 0, 5) };
    }

    internal static Size FitToWorkspace(Rectangle workArea, double width, double height, int minimumWidth, int minimumHeight) {
        return new Size(
            Math.Min(workArea.Width, Math.Max(minimumWidth, (int)Math.Round(workArea.Width * width))),
            Math.Min(workArea.Height, Math.Max(minimumHeight, (int)Math.Round(workArea.Height * height))));
    }

    ComboBox Choice(string name, params string[] values) {
        var combo = new BrowserChoice(palette) { AccessibleName = name, DropDownStyle = ComboBoxStyle.DropDownList, Width = 117 };
        combo.Items.AddRange(values);
        combo.SelectedIndex = 0;
        combo.FontChanged += delegate {
            combo.Width = Math.Max(117, values.Max(value => TextRenderer.MeasureText(value, combo.Font).Width) + 30);
        };
        if (!Contrast) {
            combo.FlatStyle = FlatStyle.Flat;
            combo.DrawMode = DrawMode.OwnerDrawFixed;
            combo.BackColor = palette.Background;
            combo.ForeColor = palette.Text;
            combo.DrawItem += delegate(object sender, DrawItemEventArgs e) {
                if (e.Index < 0) return;
                bool selected = (e.State & DrawItemState.Selected) != 0;
                using (var brush = new SolidBrush(selected ? palette.Selected : palette.Background))
                    e.Graphics.FillRectangle(brush, e.Bounds);
                var bounds = Rectangle.Inflate(e.Bounds,-5,0);
                TextRenderer.DrawText(e.Graphics,(string)combo.Items[e.Index],combo.Font,bounds,palette.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                e.DrawFocusRectangle();
            };
        }
        return combo;
    }

    internal static Button ActionButton(string label, Action action, bool primary = false, PlayerPalette palette = null) {
        var button = new BrowserButton(primary, palette) {
            Text = label, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(0, 38), Padding = new Padding(10, 0, 10, 0)
        };
        if (!Contrast && palette != null) {
            button.FlatStyle = FlatStyle.Flat;
            button.BackColor = palette.Panel;
            button.ForeColor = palette.Text;
        }
        button.Click += delegate { action(); };
        return button;
    }

    internal static Panel FieldFrame(TextBox input, int width, bool stretch, PlayerPalette palette) {
        var border = new Panel {
            BackColor = Contrast ? SystemColors.WindowFrame : palette.Line,
            Width = width, Height = 38, Margin = new Padding(3, 3, 6, 3),
            Dock = stretch ? DockStyle.Fill : DockStyle.None
        };
        var inner = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8, 0, 8, 0),
            ColumnCount = 1, RowCount = 1,
            BackColor = Contrast ? SystemColors.Window : palette.Background };
        inner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        inner.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        border.Padding = new Padding(1);
        input.BorderStyle = BorderStyle.None;
        input.BackColor = inner.BackColor;
        input.ForeColor = Contrast ? SystemColors.WindowText : palette.Text;
        input.Dock = DockStyle.None;
        input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        input.Margin = Padding.Empty;
        if (!Contrast) {
            input.GotFocus += delegate { border.BackColor = palette.Accent; };
            input.LostFocus += delegate { border.BackColor = palette.Line; };
        }
        inner.Controls.Add(input, 0, 0);
        input.FontChanged += delegate { border.Height = Math.Max(38, input.PreferredHeight + 12); };
        border.Controls.Add(inner);
        return border;
    }

    static Control ToolbarField(string title, Control field) {
        var group = new TableLayoutPanel {
            ColumnCount = 2, RowCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 0, 10, 0)
        };
        group.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        group.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        group.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        var label = Caption(title);
        label.Anchor = AnchorStyles.Left;
        label.Margin = new Padding(0, 0, 8, 0);
        field.Margin = Padding.Empty;
        var center = new Panel { Width = field.Width, Dock = DockStyle.Fill, Margin = Padding.Empty };
        center.MinimumSize = new Size(field.Width, 0);
        center.Controls.Add(field);
        center.Layout += delegate { field.Top = Math.Max(0, (center.Height - field.Height) / 2); };
        field.SizeChanged += delegate {
            if (center.MinimumSize.Width != field.Width) center.MinimumSize = new Size(field.Width, 0);
        };
        group.Controls.Add(label, 0, 0);
        group.Controls.Add(center, 1, 0);
        group.Layout += delegate {
            float height = Math.Max(42, Math.Max(label.PreferredHeight, field.Height) + 4);
            if (group.RowStyles[0].Height != height) group.RowStyles[0].Height = height;
        };
        return group;
    }

    void AddScrollChrome(Control host, Control target, bool horizontal) {
        if (Contrast) return;
        var thumb = palette.Track;
        var verticalRail = new BrowserScrollRail(target, true, palette.Panel, thumb, palette.Muted) { Visible = false };
        host.Controls.Add(verticalRail);
        BrowserScrollRail horizontalRail = null;
        if (horizontal) {
            horizontalRail = new BrowserScrollRail(target, false, palette.Panel, thumb, palette.Muted) { Visible = false };
            host.Controls.Add(horizontalRail);
        }
        scrollChrome.Add(new BrowserScrollChrome(target, verticalRail, horizontalRail));
    }

    static FlowLayoutPanel Line(params Control[] controls) {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = Padding.Empty };
        bar.Controls.AddRange(controls);
        return bar;
    }

    static TableLayoutPanel Column(params SizeType[] rows) {
        var layout = new TableLayoutPanel { ColumnCount = 1, RowCount = rows.Length, Dock = DockStyle.Fill, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (SizeType type in rows) layout.RowStyles.Add(new RowStyle(type, type == SizeType.Percent ? 1 : 0));
        return layout;
    }

    Button ButtonFor(string label, Action action, bool primary = false) {
        return ActionButton(label, action, primary, palette);
    }

    void Build() {
        var frame = Column(SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize, SizeType.Percent, SizeType.AutoSize);
        frame.Padding = new Padding(20, 16, 20, 12);
        Label title = Caption("Media browser");
        title.Font = new Font(Font.FontFamily, 17, FontStyle.Bold);
        title.Margin = new Padding(0, 0, 0, 10);
        frame.Controls.Add(title, 0, 0);

        var location = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, Margin = Padding.Empty };
        location.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        location.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        location.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        location.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        location.Controls.Add(ButtonFor("Up", delegate {
            if (folder == null) return;
            DirectoryInfo parent = Directory.GetParent(folder);
            if (parent != null) LoadFolder(parent.FullName);
        }), 0, 0);
        location.Controls.Add(FieldFrame(path, 0, true, palette), 1, 0);
        location.Controls.Add(ButtonFor("Choose folder…", ChooseFolder, true), 2, 0);
        location.Controls.Add(ButtonFor("Cache…", delegate {
            using (var settings = new CacheSettings(palette)) settings.ShowDialog(this);
        }), 3, 0);
        frame.Controls.Add(location, 0, 1);

        playButton = ButtonFor("Open selected", OpenSelected, true);
        queueButton = ButtonFor("Add to queue", AddSelected);
        separate.Margin = new Padding(10, 9, 6, 3);
        var tools = Line(ToolbarField("Find files", FieldFrame(search, 190, false, palette)),
            ToolbarField("Sort", sorting), ToolbarField("View", view), ToolbarField("Thumbnails", thumbnailSize),
            includeSubfolders, rememberFolder);
        tools.Margin = new Padding(0, 8, 0, 0);
        frame.Controls.Add(tools, 0, 2);

        var split = new SplitContainer { Dock = DockStyle.Fill, SplitterWidth = 8 };
        split.Size = new Size(1040, 500);
        split.Panel1MinSize = 295;
        split.Panel2MinSize = 365;
        split.SplitterDistance = 685;
        split.Margin = new Padding(0, 8, 0, 0);
        if (!SystemInformation.HighContrast) {
            files.BackColor = palette.Panel; files.ForeColor = palette.Text;
            queue.BackColor = palette.Panel; queue.ForeColor = palette.Text;
            folderStatus.ForeColor = palette.Muted; previewStatus.ForeColor = palette.Muted;
            emptyQueue.ForeColor = emptyPreview.ForeColor = palette.Muted;
            files.BorderStyle = queue.BorderStyle = BorderStyle.None;
            queue.DrawMode = DrawMode.OwnerDrawFixed;
            queue.ItemHeight = TextRenderer.MeasureText("Ag", Font).Height + 12;
            queue.DrawItem += delegate(object sender, DrawItemEventArgs e) {
                if (e.Index < 0) return;
                using (var brush = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? palette.Selected : palette.Panel))
                    e.Graphics.FillRectangle(brush,e.Bounds);
                TextRenderer.DrawText(e.Graphics,queue.Items[e.Index].ToString(),queue.Font,Rectangle.Inflate(e.Bounds,-4,0),palette.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                e.DrawFocusRectangle();
            };
        }
        files.OwnerDraw = true;
        files.DrawItem += DrawFile;
        files.DrawSubItem += DrawDetails;
        files.DrawColumnHeader += DrawHeader;
        files.ShowGroups = false;
        files.LargeImageList = images;
        files.FindGalleryTile = FindGalleryTile;
        files.ScaleGallery = steps => thumbnailSize.SelectedIndex =
            Math.Max(0, Math.Min(thumbnailSize.Items.Count - 1, thumbnailSize.SelectedIndex + steps));
        files.Columns.Add("Name", 285);
        files.Columns.Add("Type", 69);
        files.Columns.Add("Size", 90);
        files.Columns.Add("Modified", 148);
        var libraryPanel = Column(SizeType.AutoSize, SizeType.Percent, SizeType.AutoSize);
        libraryPanel.BackColor = Contrast ? SystemColors.Window : palette.Panel;
        libraryPanel.Padding = new Padding(10);
        var libraryBody = new Panel { Dock = DockStyle.Fill };
        libraryBody.Controls.Add(files);
        AddScrollChrome(libraryBody, files, true);
        var emptyActions = Column(SizeType.Percent, SizeType.AutoSize, SizeType.AutoSize, SizeType.Percent);
        emptyActions.BackColor = libraryPanel.BackColor;
        emptyTitle.Anchor = AnchorStyles.None;
        var clearFilter = ButtonFor("Clear filter", delegate { search.Clear(); search.Focus(); });
        clearFilter.Anchor = AnchorStyles.None;
        emptyActions.Controls.Add(emptyTitle,0,1);
        emptyActions.Controls.Add(clearFilter,0,2);
        emptyTitle.TextChanged += delegate { clearFilter.Visible = search.Text.Trim().Length > 0; };
        clearFilter.Visible = false;
        emptyLibrary.Controls.Add(emptyActions);
        libraryBody.Controls.Add(emptyLibrary);
        emptyLibrary.BringToFront();
        selectAll = ButtonFor("Select all", delegate { SelectFiles(true); });
        selectNone = ButtonFor("Select none", delegate { SelectFiles(false); });
        selectAll.AccessibleDescription = "Select all files shown. Ctrl+A in the library.";
        selectNone.AccessibleDescription = "Clear the library selection. Ctrl+Shift+A in the library.";
        quickPreview = ButtonFor("Quick Preview", OpenQuickPreview);
        quickPreview.AccessibleDescription = "Open the focused selected file in a preview window. Space in the library.";
        selectionStatus.Margin = new Padding(9, 10, 0, 0);
        if (!Contrast) selectionStatus.ForeColor = palette.Muted;
        var selectionBar = Line(selectAll, selectNone, selectionStatus);
        selectionBar.Margin = new Padding(0, 0, 0, 6);
        libraryPanel.Controls.Add(selectionBar,0,0);
        libraryPanel.Controls.Add(libraryBody,0,1);
        var libraryActions = Line(playButton, quickPreview, queueButton, separate);
        libraryActions.Margin = new Padding(0, 6, 0, 0);
        libraryPanel.Controls.Add(libraryActions,0,2);
        split.Panel1.Controls.Add(libraryPanel);

        var inspector = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal,
            SplitterWidth = 8, Size = new Size(400, 560), Panel1MinSize = 155, Panel2MinSize = 135 };
        inspector.Panel1.AccessibleName = "Media preview";
        inspector.Panel2.AccessibleName = "Playback queue";
        var previewPanel = Column(SizeType.AutoSize, SizeType.Percent, SizeType.AutoSize, SizeType.AutoSize);
        var queuePanel = Column(SizeType.AutoSize, SizeType.Percent, SizeType.AutoSize);
        previewPanel.BackColor = queuePanel.BackColor = Contrast ? SystemColors.Window : palette.Panel;
        previewPanel.Padding = queuePanel.Padding = new Padding(14, 10, 14, 10);
        previewTitle.BackColor = previewPanel.BackColor;
        previewTitle.ForeColor = Contrast ? SystemColors.WindowText : palette.Text;
        previewTitle.Height = 32;
        previewTitle.TextChanged += delegate {
            FitPreviewName();
            filenameTip.SetToolTip(previewTitle, previewTitle.Text == "Preview" ? null : previewTitle.Text);
        };
        previewTitle.SizeChanged += delegate { FitPreviewName(); };
        previewPanel.ClientSizeChanged += delegate { FitPreviewName(); };
        previewPanel.Controls.Add(previewTitle, 0, 0);
        canvas.Controls.Add(still);
        canvas.Controls.Add(emptyPreview);
        emptyPreview.BringToFront();
        previewPanel.Controls.Add(canvas, 0, 1);
        previewButton = ButtonFor("Play preview", TogglePreview);
        muted.Margin = new Padding(8, 3, 4, 3);
        muted.Padding = new Padding(3, 8, 3, 8);
        previewPanel.Controls.Add(Line(previewButton, muted), 0, 2);
        previewStatus.Margin = new Padding(0, 2, 0, 0);
        previewStatus.AutoSize = false;
        previewStatus.Dock = DockStyle.Fill;
        previewStatus.Height = Font.Height + 5;
        previewPanel.Controls.Add(previewStatus, 0, 3);
        var queueTitle = Caption("Playback queue");
        queueTitle.Font = new Font(Font, FontStyle.Bold);
        queueTitle.Margin = new Padding(0, 3, 0, 9);
        queuePanel.Controls.Add(queueTitle, 0, 0);
        var queueBody = new Panel { Dock = DockStyle.Fill };
        queueBody.Controls.Add(queue);
        AddScrollChrome(queueBody, queue, false);
        queueBody.Controls.Add(emptyQueue);
        emptyQueue.BringToFront();
        queuePanel.Controls.Add(queueBody, 0, 1);
        playQueue = ButtonFor("Play queue", delegate { OpenFiles(queue.Items.Cast<Media>().ToArray(), true); }, true);
        remove = ButtonFor("Remove", delegate {
            int index = queue.SelectedIndex;
            if (index < 0) return;
            queue.Items.RemoveAt(index);
            if (queue.Items.Count > 0) queue.SelectedIndex = Math.Min(index, queue.Items.Count - 1);
            UpdateActions();
        });
        moveUp = ButtonFor("Up", delegate { MoveQueue(-1); });
        moveDown = ButtonFor("Down", delegate { MoveQueue(1); });
        moveUp.AccessibleName = "Move queued file up";
        moveDown.AccessibleName = "Move queued file down";
        var queueActions = Line(playQueue, remove, moveUp, moveDown);
        queueActions.Margin = new Padding(0, 6, 0, 0);
        queuePanel.Controls.Add(queueActions, 0, 2);
        inspector.Panel1.Controls.Add(previewPanel);
        inspector.Panel2.Controls.Add(queuePanel);
        split.Panel2.Controls.Add(inspector);
        frame.Controls.Add(split, 0, 3);
        frame.Controls.Add(folderStatus, 0, 4);
        Controls.Add(frame);
        Load += delegate {
            var workArea = Screen.FromPoint(Cursor.Position).WorkingArea;
            float scale;
            using (var graphics = CreateGraphics()) scale = graphics.DpiX / 96f;
            MinimumSize = FitToWorkspace(workArea, 0, 0, (int)Math.Ceiling(1040 * scale), (int)Math.Ceiling(700 * scale));
            Size = FitToWorkspace(workArea, .82, .86, Math.Max(1240, MinimumSize.Width), Math.Max(780, MinimumSize.Height));
            Location = new Point(workArea.Left + (workArea.Width - Width) / 2, workArea.Top + (workArea.Height - Height) / 2);
            PerformLayout();
            int inspectorWidth = Math.Max(split.Panel2MinSize, (int)Math.Round(split.Width * .42));
            split.SplitterDistance = Math.Max(split.Panel1MinSize, split.Width - inspectorWidth - split.SplitterWidth);
            int previewHeight = (int)Math.Round(inspector.Height * .55);
            inspector.SplitterDistance = Math.Max(inspector.Panel1MinSize,
                Math.Min(previewHeight, inspector.Height - inspector.Panel2MinSize - inspector.SplitterWidth));
            int queueWidth = Math.Max(1, split.Panel2MinSize - queuePanel.Padding.Horizontal);
            int queueMinimum = queuePanel.Padding.Vertical + queueTitle.PreferredHeight + queueTitle.Margin.Vertical +
                queueActions.GetPreferredSize(new Size(queueWidth, 0)).Height + queueActions.Margin.Vertical + queue.ItemHeight * 2;
            queueMinimum = Math.Min(queueMinimum, inspector.Height - inspector.Panel1MinSize - inspector.SplitterWidth);
            if (queueMinimum > inspector.Panel2MinSize) {
                inspector.SplitterDistance = Math.Min(inspector.SplitterDistance, inspector.Height - queueMinimum - inspector.SplitterWidth);
                inspector.Panel2MinSize = queueMinimum;
            }
        };

        sorting.SelectedIndexChanged += delegate { ShowFiles(); SavePreferences(); };
        view.SelectedIndexChanged += delegate { ChangeView(); SavePreferences(); };
        thumbnailSize.SelectedIndexChanged += delegate {
            if (rebuilding) return;
            var focused = files.FocusedItem;
            ClearScrub();
            SizeGallery();
            if (focused != null) focused.EnsureVisible();
            SavePreferences();
        };
        separate.CheckedChanged += delegate { SavePreferences(); };
        rememberFolder.CheckedChanged += delegate { SavePreferences(true); };
        includeSubfolders.CheckedChanged += delegate {
            if (rebuilding) return;
            SavePreferences();
            string current = scanningFolder ?? folder;
            if (current != null) LoadFolder(current);
        };
        search.TextChanged += delegate { filtering.Stop(); filtering.Start(); };
        filtering.Tick += delegate { filtering.Stop(); ShowFiles(); };
        path.KeyDown += delegate(object sender, KeyEventArgs e) {
            if (e.KeyCode == Keys.Enter) { LoadFolder(path.Text); e.SuppressKeyPress = true; }
        };
        files.SelectedIndexChanged += delegate {
            if (!rebuilding) RefreshSelection();
        };
        files.DoubleClick += delegate { OpenSelected(); };
        files.KeyDown += delegate(object sender, KeyEventArgs e) {
            if (e.KeyCode == Keys.Enter) { OpenSelected(); e.SuppressKeyPress = true; }
            if (e.KeyCode == Keys.Space) { OpenQuickPreview(); e.SuppressKeyPress = true; }
            if (e.KeyCode == Keys.A && e.Control && !e.Alt) { SelectFiles(!e.Shift); e.SuppressKeyPress = true; }
        };
        files.MouseMove += Scrub;
        files.MouseLeave += delegate { ClearScrub(); };
        files.MouseWheel += delegate { ClearScrub(); };
        files.ClientSizeChanged += delegate { FitDetails(); SizeGallery(); };
        queue.SelectedIndexChanged += delegate { UpdateActions(); };
        queue.DoubleClick += delegate { if (queue.SelectedIndex >= 0) OpenFiles(queue.Items.Cast<Media>().Skip(queue.SelectedIndex).ToArray(), true); };
        muted.CheckedChanged += delegate {
            if (previewMedia == null) return;
            Media current = previewMedia;
            StopPreview();
            StartPreview(current);
        };
        gallery.Tick += delegate {
            foreach (var chrome in scrollChrome) chrome.Refresh();
            GalleryTick();
        };
        UpdateActions();
    }

    void LoadPreferences() {
        rebuilding = true;
        try {
            var prefs = File.ReadAllLines(preferencesFile);
            if (prefs.Length >= 4) {
                rememberFolder.Checked = RemembersFolder(prefs);
                includeSubfolders.Checked = prefs.Length >= 7 && prefs[6] == "include-subfolders";
                if (rememberFolder.Checked) path.Text = prefs[0];
                separate.Checked = prefs[1] == "multi";
                int value;
                if (Int32.TryParse(prefs[2], out value) && value >= 0 && value < sorting.Items.Count) sorting.SelectedIndex = value;
                if (Int32.TryParse(prefs[3], out value) && value >= 0 && value < view.Items.Count) view.SelectedIndex = value;
                if (prefs.Length >= 5 && Int32.TryParse(prefs[4], out value) && value >= 0 && value < thumbnailSize.Items.Count)
                    thumbnailSize.SelectedIndex = value;
            }
        } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        finally { rebuilding = false; }
        thumbnailSize.Enabled = view.SelectedIndex == 0;
    }

    static bool RemembersFolder(string[] prefs) {
        return prefs.Length < 6 || prefs[5] != "forget-folder";
    }

    void SavePreferences(bool folderPreferenceChanged = false) {
        if (rebuilding) return;
        string pending = preferencesFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var gate = new Mutex(false, @"Local\QuickMPV-BrowserSettings")) {
            bool entered = false;
            try {
                try { entered = gate.WaitOne(300); }
                catch (AbandonedMutexException) { entered = true; }
                if (!entered) throw new IOException("Another browser is saving settings.");
                bool exists = File.Exists(preferencesFile);
                // An older browser window must honor a folder preference changed by another window.
                if (!folderPreferenceChanged && exists) {
                    rebuilding = true;
                    try { rememberFolder.Checked = RemembersFolder(File.ReadAllLines(preferencesFile)); }
                    finally { rebuilding = false; }
                }
                Directory.CreateDirectory(Path.GetDirectoryName(preferencesFile));
                File.WriteAllLines(pending, new[] { rememberFolder.Checked ? (folder ?? "") : "",
                    separate.Checked ? "multi" : "single", sorting.SelectedIndex.ToString(),
                    view.SelectedIndex.ToString(), thumbnailSize.SelectedIndex.ToString(),
                    rememberFolder.Checked ? "remember-folder" : "forget-folder",
                    includeSubfolders.Checked ? "include-subfolders" : "current-folder" });
                if (exists) File.Replace(pending, preferencesFile, null);
                else File.Move(pending, preferencesFile);
            } catch (IOException) { folderStatus.Text = "Could not save browser settings."; }
            catch (UnauthorizedAccessException) { folderStatus.Text = "Could not save browser settings."; }
            finally {
                if (entered) gate.ReleaseMutex();
                if (File.Exists(pending)) {
                    try { File.Delete(pending); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }
    }

    void ChooseFolder() {
        try {
            string selected = WindowsFolderPicker.Choose(Handle, path.Text, rememberLocation: rememberFolder.Checked);
            if (selected != null) LoadFolder(selected);
        } catch (COMException error) { folderStatus.Text = "Could not open the folder picker. " + error.Message; }
    }

    async void LoadFolder(string location) {
        if (folderScan != null) folderScan.Cancel();
        var request = new CancellationTokenSource();
        folderScan = request;
        var stop = request.Token;
        NativeBrowserIndex nextIndex = null;
        try {
            string target = scanningFolder = Path.GetFullPath(location.Trim().Trim('"'));
            bool recursive = includeSubfolders.Checked;
            folderStatus.Text = "Scanning folder…";
            var entries = new List<Media>();
            await Task.Run(() => {
                nextIndex = NativeBrowserIndex.Scan(target, recursive, stop);
                nextIndex.Read((filePath, relative, size, modified, video) =>
                    entries.Add(new Media(filePath, relative, size, modified, video)));
            }, stop);
            if (closing || stop.IsCancellationRequested) return;
            StopPreview();
            folder = path.Text = target;
            galleryCaptionHeights.Clear();
            if (libraryIndex != null) libraryIndex.Dispose();
            libraryIndex = nextIndex;
            nextIndex = null;
            library = entries;
            visibleIndices = new int[entries.Count];
            ShowFiles();
            GalleryTick();
            SavePreferences();
        } catch (OperationCanceledException) { }
        catch (Exception error) {
            if (!closing && !stop.IsCancellationRequested) folderStatus.Text = "Could not read folder. " + error.Message;
        } finally {
            if (nextIndex != null) nextIndex.Dispose();
            if (ReferenceEquals(folderScan, request)) {
                folderScan = null;
                scanningFolder = null;
            }
            request.Dispose();
        }
    }

    void ApplyFileView() {
        files.View = view.SelectedIndex == 0 ? View.LargeIcon : view.SelectedIndex == 1 ? View.Details : View.List;
        thumbnailSize.Enabled = files.View == View.LargeIcon;
    }

    void ChangeView() {
        if (rebuilding) return;
        var anchor = files.FocusedItem;
        if (anchor == null && files.SelectedItems.Count > 0) anchor = files.SelectedItems[0];
        ClearScrub();
        ApplyFileView();
        FitDetails();
        SizeGallery(forceArrange: true);
        if (anchor != null) anchor.EnsureVisible();
        RefreshSelection();
        GalleryTick();
    }

    void ShowFiles() {
        if (rebuilding) return;
        var selected = new HashSet<string>(Selected().Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        string filter = search.Text.Trim();
        int count = libraryIndex == null ? 0 : libraryIndex.Query(sorting.SelectedIndex, filter, visibleIndices);
        var items = new ListViewItem[count];
        for (int i = 0; i < count; i++) {
            Media f = library[visibleIndices[i]];
            string size = FormatSize(f.Size);
            var item = new ListViewItem(new[] { f.Name, f.Kind, size, f.Modified.ToString("g") });
            item.Tag = f;
            item.ToolTipText = f.RelativePath + Environment.NewLine + size;
            items[i] = item;
        }
        rebuilding = true;
        files.BeginUpdate();
        ApplyFileView();
        files.Items.Clear();
        files.Items.AddRange(items);
        visibleItems.Clear();
        foreach (var item in items) visibleItems[((Media)item.Tag).ThumbnailIdentity] = item;
        foreach (var item in items)
            if (selected.Contains(((Media)item.Tag).Path)) item.Selected = true;
        files.EndUpdate();
        FitDetails();
        SizeGallery(forceArrange: true);
        rebuilding = false;
        folderStatus.Text = folder == null ? "Choose a folder to browse" :
            items.Length == 0 ? (filter.Length == 0 ? "No supported media in this folder" : "No files match the filter") :
            String.Format("{0:N0} {1}", items.Length, items.Length == 1 ? "file" : "files");
        RefreshSelection();
    }

    static string FormatSize(long bytes) {
        return bytes >= 1073741824 ? (bytes / 1073741824d).ToString("0.#") + " GB" :
            (bytes / 1048576d).ToString("0.#") + " MB";
    }

    void DrawFile(object sender, DrawListViewItemEventArgs e) {
        if (Contrast && files.View != View.LargeIcon) { e.DrawDefault = true; return; }
        if (files.View == View.Details) return;
        Rectangle bounds = e.Bounds;
        if (files.View != View.LargeIcon) {
            using (var brush = new SolidBrush(e.Item.Selected ? palette.Selected : palette.Panel))
                e.Graphics.FillRectangle(brush, bounds);
            TextRenderer.DrawText(e.Graphics,e.Item.Text,Font,Rectangle.Inflate(bounds,-6,0),palette.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (e.Item.Focused && files.Focused) e.DrawFocusRectangle();
            return;
        }
        bounds = GalleryBounds(e.Item);
        var media = (Media)e.Item.Tag;
        var tile = Rectangle.Inflate(bounds,-7,-2);
        if (tile.Width < 12 || tile.Height < 25) return;
        Rectangle image = ThumbnailBounds(bounds);
        Color textColor = Contrast ? (e.Item.Selected ? SystemColors.HighlightText : SystemColors.WindowText) : palette.Text;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var card = OutlinePath(tile, 7))
        using (var fill = new SolidBrush(Contrast ? (e.Item.Selected ? SystemColors.Highlight : SystemColors.Window) :
            (e.Item.Selected ? palette.Selected : palette.Background)))
        using (var stroke = new Pen(Contrast ? textColor : (e.Item.Focused && files.Focused ? palette.Accent : palette.Line))) {
            e.Graphics.FillPath(fill, card);
            e.Graphics.DrawPath(stroke, card);
        }
        Bitmap frame = media == hovered ? scrubFrame : null;
        if (frame == null) frame = CachedFrame(FrameKey(media, Poster));
        if (frame != null) {
            e.Graphics.DrawImage(frame,image);
        } else {
            using (var brush = new SolidBrush(Contrast ? SystemColors.Window : palette.Hover)) e.Graphics.FillRectangle(brush,image);
            TextRenderer.DrawText(e.Graphics,media.Kind,Font,image,Contrast ? SystemColors.WindowText : palette.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        if (media == hovered) {
            int x = image.Left + (int)Math.Round(image.Width * FramePercent(hoverBucket) / 100);
            using (var pen = new Pen(Contrast ? SystemColors.Highlight : palette.Accent, 2))
                e.Graphics.DrawLine(pen, image.Left, image.Bottom-1, x, image.Bottom-1);
        }
        var name = new Rectangle(tile.Left+9,image.Bottom+2,tile.Width-18,tile.Bottom-image.Bottom-3);
        TextRenderer.DrawText(e.Graphics,e.Item.Text,Font,name,textColor,GalleryText | TextFormatFlags.EndEllipsis);
        if (Contrast && e.Item.Focused && files.Focused) ControlPaint.DrawFocusRectangle(e.Graphics, tile);
    }

    static Rectangle ThumbnailBounds(Rectangle bounds) {
        var tile = Rectangle.Inflate(bounds,-7,-2);
        int height = Math.Max(1, Math.Min(tile.Height - 29, (tile.Width - 14) * 9 / 16));
        int width = Math.Max(1,height*16/9);
        return new Rectangle(tile.Left+(tile.Width-width)/2,tile.Top+6,width,height);
    }

    Rectangle GalleryBounds(ListViewItem item) {
        int index = item.Index;
        return index >= 0 && index < galleryTileHeights.Length ? GalleryBounds(index, GalleryOrigin()) : item.Bounds;
    }

    Rectangle GalleryBounds(int index, Point origin) {
        return new Rectangle(index % galleryColumns * galleryCell.Width - origin.X,
            galleryRowTops[index / galleryColumns] - origin.Y, galleryCell.Width, galleryTileHeights[index]);
    }

    Point GalleryOrigin() {
        const int getOrigin = 0x1029;
        var origin = Point.Empty;
        SendMessage(files.Handle, getOrigin, IntPtr.Zero, ref origin);
        origin.X = Math.Max(0, origin.X);
        return origin;
    }

    ListViewItem FindGalleryTile(Point point) {
        if (galleryTileHeights.Length == 0 || galleryTileHeights.Length != files.Items.Count) return null;
        var origin = GalleryOrigin();
        int x = point.X + origin.X;
        if (x < 0 || x / galleryCell.Width >= galleryColumns) return null;
        int row = GalleryRowAt(point.Y + origin.Y);
        int index = row * galleryColumns + x / galleryCell.Width;
        return index < galleryTileHeights.Length && GalleryBounds(index, origin).Contains(point)
            ? files.Items[index] : null;
    }

    void InvalidateTile(ListViewItem item) {
        files.Invalidate(files.View == View.LargeIcon ? GalleryBounds(item) : item.Bounds);
    }

    void DrawHeader(object sender, DrawListViewColumnHeaderEventArgs e) {
        if (Contrast) { e.DrawDefault = true; return; }
        using (var brush = new SolidBrush(palette.Hover)) e.Graphics.FillRectangle(brush,e.Bounds);
        TextRenderer.DrawText(e.Graphics,e.Header.Text,Font,Rectangle.Inflate(e.Bounds,-5,0),palette.Muted,DetailTextFlags(e.ColumnIndex));
    }

    static TextFormatFlags DetailTextFlags(int column) {
        return TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
            TextFormatFlags.NoPadding | (column == 2 ? TextFormatFlags.Right : TextFormatFlags.Left);
    }

    void DrawDetails(object sender, DrawListViewSubItemEventArgs e) {
        if (Contrast) { e.DrawDefault = true; return; }
        using (var brush = new SolidBrush(e.Item.Selected ? palette.Selected : palette.Panel)) e.Graphics.FillRectangle(brush,e.Bounds);
        string text = e.ColumnIndex == 3 && e.Bounds.Width < detailDateTimeWidth ? ((Media)e.Item.Tag).Modified.ToString("d") : e.SubItem.Text;
        TextRenderer.DrawText(e.Graphics,text,Font,Rectangle.Inflate(e.Bounds,-5,0),
            e.ColumnIndex==0 ? palette.Text : palette.Muted,DetailTextFlags(e.ColumnIndex));
        if (e.Item.Focused && files.Focused) e.DrawFocusRectangle(e.Bounds);
    }

    int detailTypeWidth, detailSizeWidth, detailShortDateWidth, detailDateTimeWidth;

    void FitDetails() {
        if (files.View != View.Details || files.Columns.Count != 4) return;
        int available = files.ClientSize.Width;
        if (detailDateTimeWidth == 0) {
            detailTypeWidth = TextRenderer.MeasureText("MPEG", Font).Width + 12;
            detailSizeWidth = TextRenderer.MeasureText("999.9 GB", Font).Width + 12;
            var dateSample = new DateTime(2026, 12, 28, 11, 58, 0);
            detailShortDateWidth = Math.Max(TextRenderer.MeasureText("Modified", Font).Width,
                TextRenderer.MeasureText(dateSample.ToString("d"), Font).Width) + 12;
            detailDateTimeWidth = TextRenderer.MeasureText(dateSample.ToString("g"), Font).Width + 12;
        }
        int date = Math.Max(detailShortDateWidth, Math.Min(detailDateTimeWidth, available / 3));
        int name = Math.Max(32, available - detailTypeWidth - detailSizeWidth - date);
        if (files.Columns[0].Width != name) files.Columns[0].Width = name;
        if (files.Columns[1].Width != detailTypeWidth) files.Columns[1].Width = detailTypeWidth;
        if (files.Columns[2].Width != detailSizeWidth) files.Columns[2].Width = detailSizeWidth;
        if (files.Columns[3].Width != date) files.Columns[3].Width = date;
    }

    void SizeGallery(bool forceArrange = false) {
        if (arrangingGallery || !files.IsHandleCreated || files.View != View.LargeIcon) return;
        arrangingGallery = true;
        try {
            using (var graphics = files.CreateGraphics()) LayoutGallery(graphics, forceArrange);
        } finally { arrangingGallery = false; }
    }

    void LayoutGallery(Graphics graphics, bool forceArrange) {
        // Reserve the vertical rail's width even when all rows fit.
        int available = Math.Max(1, files.Width - SystemInformation.VerticalScrollBarWidth);
        int width = (int)Math.Round(ThumbnailWidths[thumbnailSize.SelectedIndex] * graphics.DpiX / 96);
        width = Math.Max(32, Math.Min(width, available - 28));
        int height = width * 9 / 16;
        var cell = new Size(width + 28, height + Font.Height + GalleryPadding);
        int columns = Math.Max(1, available / cell.Width);
        if (!forceArrange && galleryCell == cell && galleryColumns == columns &&
            galleryTileHeights.Length == files.Items.Count) return;

        files.BeginUpdate();
        try {
            if (galleryCell.Width != cell.Width || galleryFontHeight != Font.Height) galleryCaptionHeights.Clear();
            galleryFontHeight = Font.Height;
            galleryCell = cell;
            galleryColumns = columns;
            galleryTileHeights = new int[files.Items.Count];
            galleryRowTops = new int[(files.Items.Count + columns - 1) / columns + 1];
            var icon = new Size(Math.Min(256, width), Math.Min(256, height + GalleryPadding));
            if (images.ImageSize != icon) images.ImageSize = icon;
            const int setIconSpacing = 0x1035;
            SendMessage(files.Handle, setIconSpacing, IntPtr.Zero, (IntPtr)((cell.Height << 16) | cell.Width));
            for (int row = 0; row + 1 < galleryRowTops.Length; row++) {
                int start = row * columns;
                int end = Math.Min(start + columns, files.Items.Count);
                int rowHeight = 0;
                for (int i = start; i < end; i++) {
                    var item = files.Items[i];
                    int tileHeight = height + MeasureGalleryCaption(graphics, item.Text, cell.Width - 32) + GalleryPadding;
                    galleryTileHeights[i] = tileHeight;
                    rowHeight = Math.Max(rowHeight, tileHeight);
                    item.Position = new Point((i - start) * cell.Width, galleryRowTops[row]);
                }
                galleryRowTops[row + 1] = galleryRowTops[row] + rowHeight;
            }
            IncludeLastGalleryRowInScrollRange();
        } finally { files.EndUpdate(); }
        files.Invalidate();
    }

    void IncludeLastGalleryRowInScrollRange() {
        if (files.Items.Count == 0) return;
        int row = galleryRowTops.Length - 2;
        int first = row * galleryColumns;
        int originY = GalleryOrigin().Y;
        int nativeBottom = 0;
        for (int i = first; i < files.Items.Count; i++)
            nativeBottom = Math.Max(nativeBottom, files.Items[i].Bounds.Bottom + originY);
        // The list view calculates its scroll range from native labels, which can end
        // above the last line of our owner-drawn captions.
        int padding = galleryRowTops[row + 1] - nativeBottom;
        if (padding <= 0) return;
        for (int i = first; i < files.Items.Count; i++)
            files.Items[i].Position = new Point((i - first) * galleryCell.Width, galleryRowTops[row] + padding);
    }

    int MeasureGalleryCaption(Graphics graphics, string text, int width) {
        int height;
        if (!galleryCaptionHeights.TryGetValue(text, out height)) {
            var measured = TextRenderer.MeasureText(graphics, text, Font, new Size(width, int.MaxValue), GalleryText);
            height = Math.Max(Font.Height, Math.Min(Font.Height * CaptionLines, measured.Height));
            galleryCaptionHeights.Add(text, height);
        }
        return height;
    }

    void FitPreviewName() {
        if (hovered != null || previewTitle.Parent == null || previewTitle.Width <= 2) return;
        var nameSize = TextRenderer.MeasureText(previewTitle.Text, previewTitle.Font,
            new Size(previewTitle.Width - 2, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        int previewBudget = Math.Max(Font.Height * 2 + 4, previewTitle.Parent.ClientSize.Height / 4);
        int limit = Math.Min(previewBudget, Font.Height * CaptionLines + 4);
        int height = Math.Max(Font.Height + 4, Math.Min(limit, nameSize.Height + 4));
        if (previewTitle.Height != height) previewTitle.Height = height;
    }

    Media[] Selected() { return files.SelectedItems.Cast<ListViewItem>().Select(item => (Media)item.Tag).ToArray(); }
    Media PrimarySelection() { return files.SelectedItems.Count == 0 ? null : (Media)files.SelectedItems[0].Tag; }

    void UpdateActions() {
        int selectedCount = files.SelectedItems.Count;
        selectionStatus.Text = selectedCount == 0 ? "" : selectedCount.ToString("N0") + " selected";
        playButton.Enabled = queueButton.Enabled = selectedCount > 0;
        quickPreview.Enabled = selectNone.Enabled = selectedCount > 0;
        selectAll.Enabled = files.Items.Count > selectedCount;
        previewButton.Enabled = preview != null || selectedCount > 0;
        playQueue.Enabled = queue.Items.Count > 0;
        remove.Enabled = queue.SelectedIndex >= 0;
        moveUp.Enabled = queue.SelectedIndex > 0;
        moveDown.Enabled = queue.SelectedIndex >= 0 && queue.SelectedIndex < queue.Items.Count - 1;
        emptyLibrary.Visible = files.Items.Count == 0;
        emptyQueue.Visible = queue.Items.Count == 0;
        emptyTitle.Text = folder == null ? "Choose a folder to get started" :
            search.Text.Length > 0 ? "No files match your filter" : "No supported media in this folder";
    }

    void SelectFiles(bool selected) {
        if (files.Items.Count == 0) return;
        rebuilding = true;
        files.BeginUpdate();
        try {
            foreach (ListViewItem item in files.Items) item.Selected = selected;
            if (selected && files.FocusedItem == null) files.Items[0].Focused = true;
        } finally {
            files.EndUpdate();
            rebuilding = false;
        }
        RefreshSelection();
        files.Focus();
    }

    void RefreshSelection() {
        ClearScrub();
        Media selected = PrimarySelection();
        if (preview != null && previewMedia != selected) StopPreview();
        else {
            if (preview == null) ShowStill(selected,Poster);
            UpdateActions();
        }
    }

    void OpenQuickPreview() {
        var focused = files.FocusedItem;
        Media media = focused != null && focused.Selected ? (Media)focused.Tag : PrimarySelection();
        if (media == null) return;
        if (!File.Exists(engine)) { folderStatus.Text = "Open a file once to install the mpv engine."; return; }
        if (!File.Exists(media.Path)) { folderStatus.Text = "This file is no longer available."; return; }
        if (quickWindow != null) {
            bool sameFile = string.Equals(quickWindow.MediaPath, media.Path, StringComparison.OrdinalIgnoreCase);
            quickWindow.Close();
            if (sameFile) { files.Focus(); return; }
        }
        StopPreview();
        ClearScrub();
        quickWindow = new QuickPreview(root,media.Path,muted.Checked,playerTheme);
        quickWindow.FormClosed += delegate { quickWindow = null; };
        quickWindow.ShowOver(this);
    }

    void AddSelected() {
        var existing = new HashSet<string>(queue.Items.Cast<Media>().Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        foreach (Media item in Selected()) if (existing.Add(item.Path)) queue.Items.Add(item);
        if (queue.SelectedIndex < 0 && queue.Items.Count > 0) queue.SelectedIndex = 0;
        UpdateActions();
    }

    void MoveQueue(int direction) {
        int from = queue.SelectedIndex, to = from + direction;
        if (from < 0 || to < 0 || to >= queue.Items.Count) return;
        object item = queue.Items[from];
        queue.Items.RemoveAt(from);
        queue.Items.Insert(to, item);
        queue.SelectedIndex = to;
    }

    void OpenSelected() { OpenFiles(Selected(), false); }

    void OpenFiles(Media[] items, bool asQueue) {
        if (items.Length == 0) return;
        if (quickWindow != null) quickWindow.Close();
        StopPreview();
        var paths = items.Select(f => f.Path).Where(File.Exists).ToArray();
        if (paths.Length == 0) { folderStatus.Text = "The selected files are no longer available."; return; }
        try {
            if (separate.Checked && !asQueue) {
                foreach (string item in paths) using (StartLauncher(Launcher.Quote(item), null)) { }
            } else if (!File.Exists(engine)) {
                using (StartLauncher(String.Join(" ", paths.Select(Launcher.Quote)), null)) { }
            } else {
                if (player == null || player.HasExited || !Directory.Exists(playerSession)) {
                    if (player != null) player.Dispose();
                    playerSession = Launcher.CreatePrivateDirectory();
                    player = StartLauncher("", playerSession);
                }
                string request = Path.Combine(playerSession, (++serial).ToString("D10", CultureInfo.InvariantCulture) + ".json");
                string payload = json.Serialize(new { replace = true, paths = paths });
                if (Encoding.UTF8.GetByteCount(payload) > 1048576) throw new IOException("Select fewer files at a time.");
                File.WriteAllText(request + ".tmp", payload, new UTF8Encoding(false));
                File.Move(request + ".tmp", request);
            }
            folderStatus.Text = paths.Length == 1 ? "Opened " + Path.GetFileName(paths[0]) :
                (separate.Checked && !asQueue ? "Opened " + paths.Length + " player windows" : "Playing " + paths.Length + " files in one window");
        } catch (Exception error) { folderStatus.Text = "Could not open media. " + error.Message; }
    }

    Process StartLauncher(string arguments, string session) {
        var start = new ProcessStartInfo(Path.Combine(root, "QuickMPV.exe"), arguments) {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true
        };
        start.EnvironmentVariables.Remove(BrowserSession);
        if (session != null) start.EnvironmentVariables[BrowserSession] = session;
        return Process.Start(start);
    }

    Process StartEngine(string arguments) {
        return Process.Start(new ProcessStartInfo(engine, arguments) {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true
        });
    }

    void TogglePreview() {
        if (preview != null) StopPreview();
        else if (PrimarySelection() != null) StartPreview(PrimarySelection());
    }

    void StartPreview(Media media) {
        if (!File.Exists(engine)) { previewStatus.Text = "Open a file once to install the mpv engine."; return; }
        if (!File.Exists(media.Path)) { previewStatus.Text = "This file is no longer available."; return; }
        try {
            uint host = unchecked((uint)canvas.Handle.ToInt64());
            preview = StartEngine("--no-config --no-terminal --idle=no --no-input-vo-keyboard --input-cursor=no --osc=no --no-media-controls " +
                "--vo=gpu --gpu-context=win --hwdec=auto-safe --wid=" + host + CacheStorage.PreparePlayerArguments() +
                (muted.Checked ? " --mute=yes" : "") + " -- " + Launcher.Quote(media.Path));
            previewMedia = media;
            still.Visible = false;
            emptyPreview.Visible = false;
            previewButton.Text = "Stop preview";
            previewTitle.Text = media.Name;
            previewStatus.Text = muted.Checked ? "Previewing in browser · muted" : "Previewing in browser";
            UpdateActions();
        } catch (Exception error) { previewStatus.Text = "Could not start preview. " + error.Message; }
    }

    void StopPreview() {
        if (preview != null) {
            try { if (!preview.HasExited) preview.Kill(); } catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            preview.Dispose();
            preview = null;
        }
        previewMedia = null;
        still.Visible = true;
        previewButton.Text = "Play preview";
        ShowStill(PrimarySelection(), Poster);
        UpdateActions();
    }

    static string FrameKey(Media media, int bucket) {
        return media.ThumbnailIdentity + "|" + bucket.ToString(CultureInfo.InvariantCulture);
    }

    Bitmap CachedFrame(string key) {
        Bitmap bitmap;
        if (!frames.TryGetValue(key, out bitmap)) return null;
        var node = frameNodes[key];
        frameRecency.Remove(node);
        frameRecency.AddFirst(node);
        return bitmap;
    }

    void StoreFrame(string key, Bitmap bitmap) {
        int limit = Math.Max(ImageLimit, VisibleGalleryCapacity() + FrameCount * 2);
        while (frames.Count >= limit) {
            var oldest = frameRecency.Last;
            while (frames[oldest.Value] == still.Image || frames[oldest.Value] == scrubFrame) oldest = oldest.Previous;
            frames[oldest.Value].Dispose();
            frames.Remove(oldest.Value);
            frameNodes.Remove(oldest.Value);
            frameRecency.Remove(oldest);
        }
        frames.Add(key, bitmap);
        frameNodes.Add(key, frameRecency.AddFirst(key));
    }

    void Scrub(object sender, MouseEventArgs e) {
        if (files.View != View.LargeIcon || preview != null) return;
        var item = FindGalleryTile(e.Location);
        var media = item == null ? null : (Media)item.Tag;
        if (media == null || !media.IsVideo) { ClearScrub(); return; }
        Rectangle bounds = ThumbnailBounds(GalleryBounds(item));
        if (!bounds.Contains(e.Location)) { ClearScrub(); return; }
        int bucket = Math.Min(FrameCount-1,(e.X-bounds.Left)*FrameCount/Math.Max(1,bounds.Width-1));
        if (hovered == media && hoverBucket == bucket) return;
        if (hovered != media) ResetScrub();
        hovered = media;
        hoverBucket = bucket;
        ShowStill(media, bucket);
        InvalidateTile(item);
        if (NeedsFrame(media, bucket)) GalleryTick();
    }

    void ClearScrub() {
        if (hovered == null) return;
        ResetScrub();
        if (preview == null) ShowStill(PrimarySelection(), Poster);
        FitPreviewName();
    }

    void ResetScrub() {
        Media previous = hovered;
        hovered = null;
        scrubFrame = null;
        ListViewItem item;
        if (previous != null && visibleItems.TryGetValue(previous.ThumbnailIdentity,out item)) InvalidateTile(item);
    }

    void ShowStill(Media media, int bucket) {
        if (preview != null) return;
        previewTitle.Text = media == null ? "Preview" : media.Name;
        Bitmap frame = null;
        bool exact = false;
        if (media != null && media.IsVideo) {
            string key = FrameKey(media, bucket);
            frame = CachedFrame(key);
            exact = frame != null;
            if (media == hovered) {
                if (exact) scrubFrame = frame;
                else frame = scrubFrame;
            }
            if (frame == null) frame = CachedFrame(FrameKey(media, Poster));
            if (frame == null && media == hovered && media == stillMedia) frame = still.Image as Bitmap;
            if (InspectorKey(media, bucket) == inspectorFrameKey) {
                frame = inspectorFrame;
                exact = true;
            }
        }
        if (still.Image != frame) still.Image = frame;
        stillMedia = frame == null ? null : media;
        if (emptyPreview.Visible != (frame == null)) emptyPreview.Visible = frame == null;
        emptyPreview.Text = media == null ? "Select a file to preview" :
            !media.IsVideo ? "Audio file" : missingFrames.Contains(FrameKey(media,bucket)) ? "Thumbnail unavailable" : "Preparing thumbnail…";
        if (hovered != null && media == hovered)
            previewStatus.Text = exact ? String.Format("Thumbnail · {0:0}%",FramePercent(bucket)) :
                missingFrames.Contains(FrameKey(media,bucket)) ? "Thumbnail unavailable" : "Scrubbing…";
        else previewStatus.Text = files.View == View.LargeIcon && files.Items.Count > 0 ? "Move across a thumbnail to scrub" : "";
    }

    static double FramePercent(int bucket) { return 3 + bucket * 94d / (FrameCount - 1); }

    int GalleryRowAt(int y) {
        int low = 0, high = galleryRowTops.Length - 1;
        while (low < high) {
            int middle = low + (high - low) / 2;
            if (galleryRowTops[middle + 1] <= y) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    IEnumerable<ListViewItem> VisibleGalleryItems() {
        if (galleryTileHeights.Length == 0 || galleryTileHeights.Length != files.Items.Count) yield break;
        var origin = GalleryOrigin();
        for (int row = GalleryRowAt(origin.Y); row + 1 < galleryRowTops.Length; row++) {
            int start = row * galleryColumns;
            if (galleryRowTops[row] - origin.Y >= files.ClientSize.Height) yield break;
            int end = Math.Min(start + galleryColumns, files.Items.Count);
            for (int i = start; i < end; i++)
                if (GalleryBounds(i, origin).IntersectsWith(files.ClientRectangle)) yield return files.Items[i];
        }
    }

    int VisibleGalleryCapacity() {
        return (files.ClientSize.Width / galleryCell.Width + 2) *
               (files.ClientSize.Height / galleryCell.Height + 2);
    }

    void GalleryTick() {
        if (preview != null && preview.HasExited) {
            int code = preview.ExitCode;
            StopPreview();
            if (code != 0) previewStatus.Text = "The preview could not be played.";
        }
        if (closing || pendingFrames.Count >= DecoderLimit || !File.Exists(engine)) return;
        while (pendingFrames.Count < DecoderLimit && RequestFrame()) { }
    }

    bool RequestFrame() {
        Media target = hovered ?? PrimarySelection();
        int bucket = hovered == null ? Poster : hoverBucket;
        if (!NeedsFrame(target, bucket)) {
            if (RequestInspectorFrame(target, bucket)) return true;
            if (files.View != View.LargeIcon) return false;
            var candidates = VisibleGalleryItems();
            target = candidates.Select(candidate => (Media)candidate.Tag).FirstOrDefault(media => NeedsFrame(media, Poster));
            bucket = Poster;
        }
        if (!NeedsFrame(target, bucket)) return false;
        string key = FrameKey(target, bucket);
        pendingFrames.Add(key);
        LoadFrame(target, bucket, key);
        return true;
    }

    static string InspectorKey(Media media, int bucket) {
        return FrameKey(media, bucket) + "|preview-768-v1";
    }

    bool RequestInspectorFrame(Media target, int bucket) {
        if (preview != null || target == null || !target.IsVideo) return false;
        string key = InspectorKey(target, bucket);
        if (key != requestedInspectorKey) {
            requestedInspectorKey = key;
            inspectorRequestTime = Stopwatch.GetTimestamp();
        }
        // Gallery frames respond immediately. Upgrade the sidebar once the pointer settles.
        if (loadingInspectorFrame || key == inspectorFrameKey || key == failedInspectorKey ||
            Stopwatch.GetTimestamp() - inspectorRequestTime < Stopwatch.Frequency / 5) return false;
        loadingInspectorFrame = true;
        pendingFrames.Add(key);
        LoadFrame(target, bucket, key, true);
        return true;
    }

    async void LoadFrame(Media target, int bucket, string key, bool inspector = false) {
        string slot = Path.Combine(scratch, "frame-" + (++decoderId).ToString(CultureInfo.InvariantCulture));
        Bitmap bitmap = await Task.Run(() => Decode(target, bucket, key, slot, inspector));
        pendingFrames.Remove(key);
        if (closing) {
            if (bitmap != null) bitmap.Dispose();
            CleanScratch();
            return;
        }
        if (inspector) {
            loadingInspectorFrame = false;
            Media current = hovered ?? PrimarySelection();
            int currentBucket = hovered == null ? Poster : hoverBucket;
            if (bitmap == null) failedInspectorKey = key;
            else if (preview == null && current != null && InspectorKey(current, currentBucket) == key) {
                var previous = inspectorFrame;
                inspectorFrameKey = key;
                inspectorFrame = bitmap;
                ShowStill(current, currentBucket);
                if (previous != null) previous.Dispose();
            } else bitmap.Dispose();
            return;
        }
        if (bitmap == null) missingFrames.Add(key);
        else StoreFrame(key, bitmap);
        ListViewItem item;
        if (visibleItems.TryGetValue(target.ThumbnailIdentity, out item)) {
            var current = (Media)item.Tag;
            if (bucket == Poster || current == hovered && bucket == hoverBucket) InvalidateTile(item);
            if (current == hovered && (bucket == hoverBucket || bucket == Poster)) ShowStill(hovered, hoverBucket);
            else if (hovered == null && current == PrimarySelection()) ShowStill(current, Poster);
        }
        BeginInvoke(new Action(GalleryTick));
    }

    bool NeedsFrame(Media target, int bucket) {
        if (target == null || !target.IsVideo) return false;
        string key = FrameKey(target, bucket);
        return !frames.ContainsKey(key) && !missingFrames.Contains(key) && !pendingFrames.Contains(key);
    }

    Bitmap Decode(Media media, int bucket, string key, string folder, bool inspector) {
        try {
            string cached = thumbnailCache.PathFor(key);
            var bitmap = thumbnailCache.Read(cached, inspector);
            if (bitmap != null) return bitmap;
            Directory.CreateDirectory(folder);
            if (!NativeBrowserIndex.DecodeThumbnail(engine, media.Path, folder, FramePercent(bucket),
                bucket == Poster, inspector)) return null;
            string image = Directory.EnumerateFiles(folder, "*.jpg").FirstOrDefault();
            if (image == null) return null;
            using (var decoded = Image.FromFile(image)) {
                thumbnailCache.Store(image, cached);
                return new Bitmap(decoded);
            }
        } catch (Exception error) {
            Debug.WriteLine(error.Message);
            return null;
        } finally {
            try {
                foreach (string file in Directory.EnumerateFiles(folder)) File.Delete(file);
                Directory.Delete(folder);
            } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    void CleanScratch() {
        if (storageCleaned || pendingFrames.Count != 0) return;
        storageCleaned = true;
        try { Directory.Delete(scratch); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    protected override void OnFormClosed(FormClosedEventArgs e) {
        closing = true;
        if (folderScan != null) folderScan.Cancel();
        if (libraryIndex != null) {
            libraryIndex.Dispose();
            libraryIndex = null;
        }
        gallery.Stop();
        filtering.Stop();
        StopPreview();
        still.Image = null;
        if (inspectorFrame != null) inspectorFrame.Dispose();
        foreach (var bitmap in frames.Values) bitmap.Dispose();
        images.Dispose();
        filenameTip.Dispose();
        gallery.Dispose();
        filtering.Dispose();
        if (player != null) player.Dispose();
        CleanScratch();
        base.OnFormClosed(e);
    }
}
