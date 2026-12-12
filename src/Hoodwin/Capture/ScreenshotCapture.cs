using System.Drawing.Imaging;
using System.Runtime.InteropServices;

internal sealed class ScreenshotDraft(ImageSelection initialImage, string chat, AttachedWindow target,
    ScreenshotSource? source = null, bool correction = false)
{
    ImageSelection? image = initialImage;
    public ImageSelection Image => image ?? throw new ObjectDisposedException(nameof(ScreenshotDraft));
    internal ScreenshotSource? Source { get; private set; } = source;
    internal bool HdrCorrection { get; private set; } = correction;
    internal void ReplaceImage(ImageSelection value, bool correction) { image = value; HdrCorrection = correction; }
    internal void Release() { Source = null; image = null; }
    public string Chat { get; } = chat;
    public AttachedWindow Target { get; } = target;
    public bool Matches(string? chat, AttachedWindow? target) => Chat == chat && Target == target;
}

internal readonly record struct ScreenshotGeometry(Rectangle Client, Rectangle Visible)
{
    internal Rectangle VisibleInSource(Rectangle source)
    {
        var relative = Visible;
        relative.Offset(-source.X, -source.Y);
        return relative;
    }
}

// Captures the selected foreground client after the overlay owner hides its windows.
internal static class ScreenshotCapture
{
    const uint SourceCopyWithLayeredWindows = 0x40CC0020;
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)] static extern bool BitBlt(IntPtr destination, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);
    [DllImport("dwmapi.dll")] internal static extern int DwmFlush();
    internal static Rectangle VisibleBounds(Rectangle client, IEnumerable<Rectangle> screens, IReadOnlyList<Rectangle>? taskbars = null)
    {
        var bars = taskbars ?? [];
        var visible = screens.Select(screen => Rectangle.Intersect(client, screen))
            .Select(area => bars.Aggregate(area, TaskbarBounds.Clip))
            .Where(area => area.Width > 0 && area.Height > 0).ToArray();
        if (visible.Length == 0) return Rectangle.Empty;
        if (visible.Length == 1) return visible[0];
        var bounds = visible.Aggregate(Rectangle.Union);
        using var region = new Region(bounds);
        foreach (var area in visible) region.Exclude(area);
        using var matrix = new System.Drawing.Drawing2D.Matrix();
        // A rectangular screenshot cannot span gaps in the monitor layout.
        return region.GetRegionScans(matrix).Length == 0
            ? bounds : visible.MaxBy(area => (long)area.Width * area.Height);
    }

    internal static ScreenshotGeometry? ReadGeometry(IntPtr window) =>
        Native.ClientBounds(window) is { } client
            ? new(client, VisibleBounds(client, Screen.AllScreens.Select(screen => screen.Bounds), TaskbarBounds.Above(window))) : null;

    static ScreenshotGeometry RequireGeometry(AttachedWindow target, IGameProcesses processes, string phase,
        Action<string, IntPtr, Rectangle?>? trace)
    {
        if (!target.Valid(processes) || Native.GetForegroundWindow() != target.Handle ||
            !Native.IsWindowVisible(target.Handle) || Native.IsIconic(target.Handle)) {
            trace?.Invoke(phase + "-invalid-target", IntPtr.Zero, null);
            throw UiMessage.Resource("CaptureFocus").AsException(text => new InvalidOperationException(text));
        }
        var geometry = ReadGeometry(target.Handle)
            ?? throw UiMessage.Resource("NoGamePosition").AsException(text => new IOException(text));
        if (geometry.Visible.IsEmpty) {
            trace?.Invoke(phase + "-offscreen", IntPtr.Zero, geometry.Client);
            throw UiMessage.Resource("CaptureOffscreen").AsException(text => new InvalidOperationException(text));
        }
        return geometry;
    }

    static void CheckSize(Rectangle bounds)
    {
        if ((long)bounds.Width * bounds.Height > ImageSelection.MaxImagePixels)
            throw UiMessage.Resource("CaptureTooLarge", ImageSelection.MaxImageMegapixels).AsException(text => new InvalidOperationException(text));
    }

    internal static ScreenshotSource CaptureSource(AttachedWindow target, IGameProcesses processes, ScreenshotGeometry expected,
        bool windowCapture, Action<string, IntPtr, Rectangle?>? trace)
    {
        const string BeforeCopy = "before-copy", AfterCopy = "after-copy";
        DwmFlush();
        var geometry = RequireGeometry(target, processes, BeforeCopy, trace);
        if (geometry != expected) throw UiMessage.Resource("GameMoved").AsException(text => new IOException(text));
        var bounds = windowCapture ? geometry.Client : geometry.Visible;
        CheckSize(bounds);
        trace?.Invoke(windowCapture ? "window-copy" : "display-copy", IntPtr.Zero, bounds);
        ScreenshotSource source;
        if (windowCapture) {
            source = WindowGraphicsCapture.Capture(target.Handle, bounds);
        } else {
            bool hdr = HdrNative.RequiresHdr(bounds);
            if (hdr && !Screen.AllScreens.Any(screen => screen.Bounds.Contains(bounds)))
                throw UiMessage.Resource("OneMonitor").AsException(text => new IOException(text));
            if (RequireGeometry(target, processes, BeforeCopy, trace) != geometry)
                throw UiMessage.Resource("GameMoved").AsException(text => new IOException(text));
            source = hdr ? new(HdrNative.Capture(bounds)) : CaptureSdr(bounds);
            if (!hdr && HdrNative.RequiresHdr(bounds)) throw UiMessage.Resource("HdrChanged").AsException(text => new IOException(text));
        }
        if (RequireGeometry(target, processes, AfterCopy, trace) != geometry)
            throw UiMessage.Resource("GameMoved").AsException(text => new IOException(text));
        trace?.Invoke("capture-succeeded", IntPtr.Zero, bounds);
        return source;
    }

    internal static ScreenshotSource CaptureSdrSource(AttachedWindow target, IGameProcesses processes, Action<string, IntPtr, Rectangle?>? trace = null)
    {
        DwmFlush();
        var geometry = RequireGeometry(target, processes, "before-copy", trace);
        CheckSize(geometry.Visible);
        var source = CaptureSdr(geometry.Visible);
        if (RequireGeometry(target, processes, "after-copy", trace) != geometry)
            throw UiMessage.Resource("GameMoved").AsException(text => new IOException(text));
        trace?.Invoke("capture-succeeded", IntPtr.Zero, geometry.Visible);
        return source;
    }

    static ScreenshotSource CaptureSdr(Rectangle bounds)
    {
        using var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(bitmap)) {
            var screen = GetDC(IntPtr.Zero);
            if (screen == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try {
                var destination = graphics.GetHdc();
                try {
                    // SRCCOPY | CAPTUREBLT includes layered overlays within these bounds.
                    if (!BitBlt(destination, 0, 0, bounds.Width, bounds.Height, screen, bounds.X, bounds.Y, SourceCopyWithLayeredWindows))
                        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                } finally { graphics.ReleaseHdc(destination); }
            } finally { ReleaseDC(IntPtr.Zero, screen); }
        }
        return new(ScreenshotEncoding.SelectionSource(bitmap));
    }
}
