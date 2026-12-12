using System.Drawing.Imaging;
using System.Runtime.InteropServices;

internal static class WindowGraphicsCapture
{
    const int BgraBytesPerPixel = 4;

    [DllImport("HdrCaptureNative.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int CaptureWindow(IntPtr window, HdrNative.Rect client, HdrNative.Rect monitor,
        IntPtr pixels, uint capacity, out HdrNative.Info info);

    internal static unsafe ScreenshotSource Capture(IntPtr window, Rectangle client)
    {
        var monitor = HdrNative.Rect.From(Screen.FromHandle(window).Bounds);
        HdrNative.Check(HdrNative.ProbeInfo(monitor, out var output));
        int bytesPerPixel = output.Hdr ? HdrFrame.RgbaHalfBytesPerPixel : BgraBytesPerPixel;
        var bytes = GC.AllocateUninitializedArray<byte>(checked(client.Width * client.Height * bytesPerPixel));
        HdrNative.Info captured;
        int result;
        fixed (byte* pixels = bytes)
            result = CaptureWindow(window, HdrNative.Rect.From(client), monitor, (IntPtr)pixels, (uint)bytes.Length, out captured);
        if (result < 0)
            throw UiMessage.Resource("WindowGraphicsCaptureFailed", $"0x{result:X8}").AsException(text => new IOException(text, result));
        if (captured.Hdr != output.Hdr) throw UiMessage.Resource("HdrChanged").AsException(text => new IOException(text));
        if (captured.Hdr) return new(new HdrFrame(bytes, client.Width, client.Height, captured));

        using var bitmap = new Bitmap(client.Width, client.Height, PixelFormat.Format32bppRgb);
        var data = bitmap.LockBits(new Rectangle(Point.Empty, client.Size), ImageLockMode.WriteOnly, bitmap.PixelFormat);
        try {
            int rowBytes = checked(client.Width * BgraBytesPerPixel);
            for (int y = 0; y < client.Height; y++)
                Marshal.Copy(bytes, y * rowBytes, data.Scan0 + y * data.Stride, rowBytes);
        } finally { bitmap.UnlockBits(data); }
        return new(ScreenshotEncoding.SelectionSource(bitmap));
    }
}
