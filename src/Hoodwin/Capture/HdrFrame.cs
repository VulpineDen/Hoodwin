using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;

// The original FP16 pixels stay in memory until the screenshot draft is released.
internal sealed class HdrFrame(byte[] bytes, int width, int height, HdrNative.Info info)
{
    internal const float ScRgbReferenceWhiteNits = 80f;
    internal const int RgbaHalfBytesPerPixel = 8;
    static readonly Vector3 Rec709LuminanceWeights = new(.2126f, .7152f, .0722f);

    internal byte[] Bytes { get; } = bytes;
    internal int Width { get; } = width;
    internal int Height { get; } = height;
    internal HdrNative.Info Info { get; } = info;
    HdrExposure? exposure;
    float? peak;
    internal HdrExposure AutoExposure => exposure ??= HdrExposure.Measure(this);
    internal float Peak => peak ??= MeasurePeak();
    internal static float Luminance(Vector3 rgb) => Vector3.Dot(rgb, Rec709LuminanceWeights);
    internal Vector3 Linear(int x, int y)
    {
        var values = MemoryMarshal.Cast<byte, Half>(Bytes.AsSpan((y * Width + x) * RgbaHalfBytesPerPixel, RgbaHalfBytesPerPixel));
        return new((float)values[0], (float)values[1], (float)values[2]);
    }
    float MeasurePeak()
    {
        float maximum = float.NegativeInfinity;
        for (int y = 0; y < Height; y++) for (int x = 0; x < Width; x++) {
            var v = Linear(x, y);
            if (float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z)) maximum = Math.Max(maximum, Luminance(v) * ScRgbReferenceWhiteNits);
        }
        if (!float.IsFinite(maximum)) throw UiMessage.Resource("NoHdrSamples").AsException(text => new InvalidDataException(text));
        return maximum;
    }
    internal HdrFrame Crop(Rectangle rect)
    {
        if (rect.Width < 1 || rect.Height < 1 || !new Rectangle(0, 0, Width, Height).Contains(rect)) throw new ArgumentOutOfRangeException(nameof(rect));
        var cropped = new byte[checked(rect.Width * rect.Height * RgbaHalfBytesPerPixel)];
        for (int y = 0; y < rect.Height; y++)
            Buffer.BlockCopy(Bytes, ((rect.Y + y) * Width + rect.X) * RgbaHalfBytesPerPixel,
                cropped, y * rect.Width * RgbaHalfBytesPerPixel, rect.Width * RgbaHalfBytesPerPixel);
        // Exposure and original peak belong to the full captured scene, not the crop.
        return new(cropped, rect.Width, rect.Height, Info) { exposure = Info.SdrWhiteNits > 0 ? AutoExposure : null, peak = Peak };
    }
    internal static byte Encode(float x)
    {
        const float linearCutoff = .0031308f, linearScale = 12.92f;
        const float powerScale = 1.055f, gamma = 2.4f, offset = .055f;
        x = Math.Clamp(float.IsFinite(x) ? x : 0, 0, 1);
        return (byte)Math.Clamp((int)MathF.Round(byte.MaxValue * (x <= linearCutoff ? linearScale * x : powerScale * MathF.Pow(x, 1 / gamma) - offset)), 0, byte.MaxValue);
    }
    internal unsafe Bitmap Render(bool correction)
    {
        const int RgbaChannels = 4, RgbChannels = 3, BgraBytesPerPixel = 4;
        const int MinimumToneMapInputPeakNits = 80;
        byte[] pixels = Bytes;
        if (correction && Info.Hdr) {
            float ev = AutoExposure.Ev;
            var input = Bytes;
            if (ev != 0) {
                input = (byte[])Bytes.Clone();
                var halves = MemoryMarshal.Cast<byte, Half>(input.AsSpan());
                float multiplier = MathF.Pow(2, ev);
                for (int i = 0; i < halves.Length; i += RgbaChannels) for (int c = 0; c < RgbChannels; c++) halves[i + c] = (Half)((float)halves[i + c] * multiplier);
            }
            pixels = new byte[Bytes.Length];
            fixed (byte* src = input) fixed (byte* dst = pixels)
                // Keep the user-accepted original-peak policy, including after exposure.
                HdrNative.Check(HdrNative.ProbeWindowsToneMap((uint)Width, (uint)Height, (IntPtr)src, (IntPtr)dst, (uint)pixels.Length, Math.Max(MinimumToneMapInputPeakNits, Peak)));
        }
        var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new(0, 0, Width, Height), ImageLockMode.WriteOnly, bitmap.PixelFormat);
        try {
            var halves = MemoryMarshal.Cast<byte, Half>(pixels.AsSpan());
            for (int y = 0; y < Height; y++) {
                byte* row = (byte*)data.Scan0 + y * data.Stride;
                for (int x = 0; x < Width; x++) {
                    int at = (y * Width + x) * RgbaChannels;
                    row[x * BgraBytesPerPixel] = Encode((float)halves[at + 2]); row[x * BgraBytesPerPixel + 1] = Encode((float)halves[at + 1]);
                    row[x * BgraBytesPerPixel + 2] = Encode((float)halves[at]); row[x * BgraBytesPerPixel + 3] = byte.MaxValue;
                }
            }
        } finally { bitmap.UnlockBits(data); }
        return bitmap;
    }
}

internal static class HdrNative
{
    internal const uint DxgiFormatR16G16B16A16Float = 10;
    const uint DxgiColorSpaceRgbFullG2084NoneP2020 = 12;
    const uint DxgiModeRotationIdentity = 1;
    [StructLayout(LayoutKind.Sequential)] internal struct Rect(int left, int top, int right, int bottom)
    {
        public int Left = left, Top = top, Right = right, Bottom = bottom;
        internal static Rect From(Rectangle r) => new(r.Left, r.Top, r.Right, r.Bottom);
    }
    [StructLayout(LayoutKind.Sequential)] internal struct Info
    {
        public int Left, Top, Width, Height;
        public uint Format, ColorSpace, Bits, Rotation;
        public float MinNits, MaxNits, FullFrameNits, SdrWhiteNits;
        public uint ProtectedMasked;
        internal readonly bool Hdr => ColorSpace == DxgiColorSpaceRgbFullG2084NoneP2020;
    }
    [DllImport("HdrCaptureNative.dll", CallingConvention = CallingConvention.Cdecl)] internal static extern int ProbeInfo(Rect rect, out Info info);
    [DllImport("HdrCaptureNative.dll", CallingConvention = CallingConvention.Cdecl)] static extern int ProbeCapture(Rect rect, IntPtr pixels, uint bytes, out Info info);
    [DllImport("HdrCaptureNative.dll", CallingConvention = CallingConvention.Cdecl)] internal static extern int ProbeWindowsToneMap(uint width, uint height, IntPtr source, IntPtr destination, uint bytes, float peak);
    internal static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }
    internal static bool RequiresHdr(Rectangle bounds)
    {
        bool hdr = false;
        foreach (var screen in Screen.AllScreens.Where(s => s.Bounds.IntersectsWith(bounds))) {
            Check(ProbeInfo(Rect.From(screen.Bounds), out var info));
            hdr |= info.Hdr;
        }
        return hdr;
    }
    internal static unsafe HdrFrame Capture(Rectangle bounds)
    {
        Check(ProbeInfo(Rect.From(bounds), out var before));
        if (before.Rotation != DxgiModeRotationIdentity) throw UiMessage.Resource("HdrRotated").AsException(text => new IOException(text));
        var bytes = new byte[checked(bounds.Width * bounds.Height * HdrFrame.RgbaHalfBytesPerPixel)];
        Info info;
        int hr;
        fixed (byte* pixels = bytes) hr = ProbeCapture(Rect.From(bounds), (IntPtr)pixels, (uint)bytes.Length, out info);
        if (info.ProtectedMasked != 0) throw UiMessage.Resource("ProtectedCapture").AsException(text => new IOException(text));
        Check(hr);
        if (!info.Hdr || info.Format != DxgiFormatR16G16B16A16Float) throw UiMessage.Resource("HdrChanged").AsException(text => new IOException(text));
        return new(bytes, bounds.Width, bounds.Height, info);
    }
}
