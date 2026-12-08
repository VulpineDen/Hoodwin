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

// Captures visible client pixels only, after the overlay owner hides its windows.
internal static class ScreenshotCapture
{
    const uint SourceCopyWithLayeredWindows = 0x40CC0020;
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)] static extern bool BitBlt(IntPtr destination, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);
    [DllImport("dwmapi.dll")] internal static extern int DwmFlush();
    internal static bool ValidBounds(Rectangle bounds, IEnumerable<Rectangle> screens)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || (long)bounds.Width * bounds.Height > ImageSelection.MaxImagePixels) return false;
        using var region = new Region(bounds);
        foreach (var screen in screens) region.Exclude(screen);
        using var matrix = new System.Drawing.Drawing2D.Matrix();
        return region.GetRegionScans(matrix).Length == 0;
    }
    static Rectangle Bounds(AttachedWindow target, IGameProcesses processes, string phase, Action<string, IntPtr, Rectangle?>? trace)
    {
        if (!target.Valid(processes) || Native.GetForegroundWindow() != target.Handle ||
            !Native.IsWindowVisible(target.Handle) || Native.IsIconic(target.Handle) ||
            !Native.GetClientRect(target.Handle, out var rect)) {
            trace?.Invoke(phase + "-invalid-target", IntPtr.Zero, null);
            throw UiMessage.Resource("CaptureFocus").AsException(text => new InvalidOperationException(text));
        }
        var bounds = Native.ClientRectangleOnScreen(target.Handle, rect)
            ?? throw UiMessage.Resource("NoGamePosition").AsException(text => new IOException(text));
        if (!ValidBounds(bounds, Screen.AllScreens.Select(s => s.Bounds))) {
            trace?.Invoke(phase + "-invalid-bounds", IntPtr.Zero, bounds);
            throw UiMessage.Resource("CaptureOffscreen", ImageSelection.MaxImageMegapixels).AsException(text => new InvalidOperationException(text));
        }
        // Include other overlays exactly as displayed inside the game's client area.
        // Foreground/identity/geometry checks constrain capture, not window opacity.
        return bounds;
    }
    public static ImageSelection Capture(AttachedWindow target, IGameProcesses processes)
        => Capture(target, processes, null);
    internal static ScreenshotSource CaptureSource(AttachedWindow target, IGameProcesses processes, Action<string, IntPtr, Rectangle?>? trace)
    {
        DwmFlush();
        var bounds = Bounds(target, processes, "before-copy", trace);
        if (!HdrNative.RequiresHdr(bounds)) {
            // Check foreground and geometry again after probing the display mode.
            var source = Capture(target, processes, trace, forSelection: true);
            if (HdrNative.RequiresHdr(bounds)) throw UiMessage.Resource("HdrChanged").AsException(text => new IOException(text));
            return new(source);
        }
        if (!Screen.AllScreens.Any(s => s.Bounds.Contains(bounds))) throw UiMessage.Resource("OneMonitor").AsException(text => new IOException(text));
        var frame = HdrNative.Capture(bounds);
        if (Bounds(target, processes, "after-copy", trace) != bounds) throw UiMessage.Resource("GameMoved").AsException(text => new IOException(text));
        trace?.Invoke("capture-succeeded", IntPtr.Zero, bounds);
        return new(frame);
    }
    internal static ImageSelection Capture(AttachedWindow target, IGameProcesses processes, Action<string, IntPtr, Rectangle?>? trace, bool forSelection = false)
    {
        DwmFlush();
        var bounds = Bounds(target, processes, "before-copy", trace);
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
        if (Bounds(target, processes, "after-copy", trace) != bounds) throw UiMessage.Resource("GameMoved").AsException(text => new IOException(text));
        var image = forSelection ? ScreenshotEncoding.SelectionSource(bitmap) : ScreenshotEncoding.Encode(bitmap, "game");
        trace?.Invoke("capture-succeeded", IntPtr.Zero, bounds);
        return image;
    }
}
