using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Clip the native scrollbar pixels while retaining the control's scrollable client area.
internal sealed class BrowserScrollChrome : NativeWindow {
    [StructLayout(LayoutKind.Sequential)]
    struct Rect { internal int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    static extern bool GetClientRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")]
    static extern int SetWindowRgn(IntPtr window, IntPtr region, bool redraw);
    [DllImport("gdi32.dll")]
    static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr handle);

    readonly Control target;
    readonly BrowserScrollRail vertical, horizontal;
    Size clippedSize;
    bool refreshing;

    internal BrowserScrollChrome(Control target, BrowserScrollRail vertical, BrowserScrollRail horizontal) {
        this.target = target;
        this.vertical = vertical;
        this.horizontal = horizontal;
        target.HandleCreated += delegate {
            clippedSize = Size.Empty;
            AssignHandle(target.Handle);
            Refresh();
        };
        target.HandleDestroyed += delegate { ReleaseHandle(); };
        if (target.IsHandleCreated) AssignHandle(target.Handle);
    }

    internal void Refresh() {
        if (Handle == IntPtr.Zero || refreshing) return;
        Rect client, window;
        if (!GetClientRect(Handle, out client) || !GetWindowRect(Handle, out window)) return;
        int width = client.Right, height = client.Bottom;
        if (width <= 0 || height <= 0) return;
        int windowWidth = window.Right - window.Left, windowHeight = window.Bottom - window.Top;
        refreshing = true;
        try {
            var size = width < windowWidth || height < windowHeight ? new Size(width, height) : Size.Empty;
            if (clippedSize != size) {
                IntPtr region = size.IsEmpty ? IntPtr.Zero : CreateRectRgn(0, 0, width, height);
                if ((size.IsEmpty || region != IntPtr.Zero) && SetWindowRgn(Handle, region, true) != 0)
                    clippedSize = size;
                else if (region != IntPtr.Zero) DeleteObject(region);
            }
            var origin = target.Location;
            vertical.RefreshPosition(new Rectangle(origin.X + width, origin.Y, windowWidth - width, windowHeight), height);
            if (horizontal != null)
                horizontal.RefreshPosition(new Rectangle(origin.X, origin.Y + height, width, windowHeight - height), width);
        } finally { refreshing = false; }
    }

    protected override void WndProc(ref Message message) {
        const int ncPaint = 0x0085, windowPositionChanged = 0x0047, styleChanged = 0x007D;
        if (message.Msg == ncPaint) {
            message.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref message);
        if (message.Msg == windowPositionChanged || message.Msg == styleChanged) Refresh();
    }
}

internal sealed class BrowserScrollRail : Control {
    [StructLayout(LayoutKind.Sequential)]
    struct ScrollInfo {
        internal int Size, Mask, Min, Max, Page, Position, TrackPosition;
    }

    [DllImport("user32.dll")]
    static extern bool GetScrollInfo(IntPtr window, int bar, ref ScrollInfo info);

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wparam, IntPtr lparam);

    readonly Control target;
    readonly bool vertical;
    readonly Color track, thumb, activeThumb;
    Rectangle grip;
    ScrollInfo range;
    int trackLength, grabOffset;
    bool dragging;

    internal BrowserScrollRail(Control target, bool vertical, Color background, Color thumb, Color active) {
        this.target = target;
        this.vertical = vertical;
        track = background;
        this.thumb = thumb;
        activeThumb = active;
        TabStop = false;
        SetStyle(ControlStyles.Selectable, false);
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
    }

    internal void RefreshPosition(Rectangle bounds, int clientLength) {
        if (!target.IsHandleCreated) return;
        int thickness = vertical ? bounds.Width : bounds.Height;
        var info = new ScrollInfo { Size = Marshal.SizeOf(typeof(ScrollInfo)), Mask = 7 };
        if (thickness <= 0 || !GetScrollInfo(target.Handle, vertical ? 1 : 0, ref info) ||
            info.Max - info.Min < Math.Max(1, info.Page) || clientLength <= 6) {
            Visible = false;
            grip = Rectangle.Empty;
            return;
        }
        if (Bounds != bounds) Bounds = bounds;
        range = info;
        trackLength = clientLength - 6;
        int span = info.Max - info.Min + 1;
        int length = Math.Min(trackLength, Math.Max(18, (int)Math.Round(trackLength * (double)info.Page / span)));
        int offset = 3 + (int)Math.Round((trackLength - length) * (info.Position - info.Min) / (double)(span - Math.Max(1, info.Page)));
        int inset = Math.Max(1, thickness / 4);
        var next = vertical ? new Rectangle(inset, offset, thickness - inset * 2, length)
            : new Rectangle(offset, inset, length, thickness - inset * 2);
        if (grip != next) { grip = next; Invalidate(); }
        if (!Visible) {
            BringToFront();
            Visible = true;
        }
    }

    void RefreshThumb() {
        RefreshPosition(Bounds, vertical ? target.ClientSize.Height : target.ClientSize.Width);
    }

    protected override void OnPaint(PaintEventArgs e) {
        e.Graphics.Clear(track);
        int diameter = Math.Min(grip.Width, grip.Height);
        if (diameter <= 0) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var shape = new GraphicsPath())
        using (var brush = new SolidBrush(dragging || ClientRectangle.Contains(PointToClient(MousePosition)) ? activeThumb : thumb)) {
            shape.AddArc(grip.Left, grip.Top, diameter, diameter, 180, 90);
            shape.AddArc(grip.Right - diameter, grip.Top, diameter, diameter, 270, 90);
            shape.AddArc(grip.Right - diameter, grip.Bottom - diameter, diameter, diameter, 0, 90);
            shape.AddArc(grip.Left, grip.Bottom - diameter, diameter, diameter, 90, 90);
            shape.CloseFigure();
            e.Graphics.FillPath(brush, shape);
        }
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Invalidate(); }

    protected override void WndProc(ref Message message) {
        if (target != null && target.IsHandleCreated && (message.Msg == 0x020A || message.Msg == 0x020E)) {
            message.Result = SendMessage(target.Handle, message.Msg, message.WParam, message.LParam);
            RefreshThumb();
            return;
        }
        base.WndProc(ref message);
    }

    protected override void OnMouseDown(MouseEventArgs e) {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        RefreshThumb();
        if (grip.IsEmpty) return;
        int cursor = vertical ? e.Y : e.X;
        int start = vertical ? grip.Top : grip.Left;
        if (!grip.Contains(e.Location)) {
            SendMessage(target.Handle, vertical ? 0x115 : 0x114, (IntPtr)(cursor < start ? 2 : 3), IntPtr.Zero);
            RefreshThumb();
            return;
        }
        dragging = true;
        grabOffset = cursor - start;
        Capture = true;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        if (!dragging) return;
        int travel = trackLength - (vertical ? grip.Height : grip.Width);
        if (travel <= 0) return;
        int offset = Math.Max(0, Math.Min(travel, (vertical ? e.Y : e.X) - grabOffset - 3));
        int requested = range.Min + (int)Math.Round(offset * (range.Max - range.Min + 1 - Math.Max(1, range.Page)) / (double)travel);
        if (target is ListBox) {
            ((ListBox)target).TopIndex = requested;
        } else {
            const int listScroll = 0x1014, getColumnWidth = 0x101D;
            var list = (ListView)target;
            int delta = requested - range.Position;
            if (vertical && list.View == View.Details && list.Items.Count != 0)
                delta *= list.GetItemRect(0).Height;
            if (!vertical && list.View == View.List)
                delta *= SendMessage(target.Handle, getColumnWidth, IntPtr.Zero, IntPtr.Zero).ToInt32();
            SendMessage(target.Handle, listScroll, (IntPtr)(vertical ? 0 : delta), (IntPtr)(vertical ? delta : 0));
        }
        RefreshThumb();
    }

    protected override void OnMouseUp(MouseEventArgs e) {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left) Capture = false;
    }

    protected override void OnMouseCaptureChanged(EventArgs e) {
        base.OnMouseCaptureChanged(e);
        if (Capture) return;
        dragging = false;
        Invalidate();
    }
}
