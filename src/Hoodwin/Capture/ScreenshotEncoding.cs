using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

// Selection pixels and upload payloads have different lifetimes and limits.
internal static class ScreenshotEncoding
{
    const int MaxPngBytesWithoutCompressionTrial = 512 * 1024;
    const int MinimumJpegSavingsPercent = 25;
    const long PreferredJpegQuality = 90;
    static readonly Lazy<ImageCodecInfo> JpegCodec = new(() =>
        ImageCodecInfo.GetImageEncoders().Single(c => c.FormatID == ImageFormat.Jpeg.Guid));

    internal static ImageSelection SelectionSource(Bitmap pixels)
    {
        // Lossless, uncompressed memory only. The 8 MiB upload limit does not apply
        // before the user chooses a rectangle; capture's 64 MP bound still applies.
        using var output = new MemoryStream(); pixels.Save(output, ImageFormat.Bmp);
        return new(output.ToArray(), "selection.bmp", "image/bmp", "selection");
    }

    internal static ImageSelection Encode(Bitmap pixels, string source, int maxBytes = ImageSelection.MaxBytes, bool compress = true)
    {
        if (maxBytes <= 0) throw new IOException("This connection has no room for an image in the draft.");
        using (var png = new MemoryStream()) {
            pixels.Save(png, ImageFormat.Png);
            if (png.Length <= maxBytes) {
                if (compress && TryOptionalJpeg(pixels, png.Length) is { } candidate)
                    return Payload(candidate, "jpg", "image/jpeg", source);
                return Payload(png.ToArray(), "png", "image/png", source);
            }
        }
        byte[] bytes = [];
        ReadOnlySpan<long> fullResolutionJpegQualities = [PreferredJpegQuality, 80, 70];
        foreach (long quality in fullResolutionJpegQualities) {
            bytes = Jpeg(pixels, quality);
            if (bytes.Length <= maxBytes) return Payload(bytes, "jpg", "image/jpeg", source);
        }
        // Keep the entire selected rectangle. Only unusually large/noisy images
        // need fewer pixels after the full-resolution JPEG attempts.
        const double maxInitialScale = 0.85;
        const double targetByteBudgetFraction = 0.85;
        const double resizeStepFactor = 0.8;
        const long resizedJpegQuality = 80;
        double scale = Math.Min(maxInitialScale, Math.Sqrt(maxBytes * targetByteBudgetFraction / bytes.Length));
        while (true) {
            int width = Math.Max(1, (int)(pixels.Width * scale));
            int height = Math.Max(1, (int)(pixels.Height * scale));
            using var resized = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (var graphics = Graphics.FromImage(resized)) {
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.DrawImage(pixels, new Rectangle(0, 0, width, height), 0, 0, pixels.Width, pixels.Height, GraphicsUnit.Pixel);
            }
            bytes = Jpeg(resized, resizedJpegQuality);
            if (bytes.Length <= maxBytes) return Payload(bytes, "jpg", "image/jpeg", source) with { Resized = true };
            if (width == 1 && height == 1) throw new IOException("Even the smallest image exceeds this connection’s attachment or frame limit.");
            scale *= resizeStepFactor;
        }
    }

    internal static long MaxOptionalJpegBytes(long pngBytes) => pngBytes <= MaxPngBytesWithoutCompressionTrial
        ? 0 : pngBytes * (100 - MinimumJpegSavingsPercent) / 100;

    static byte[]? TryOptionalJpeg(Bitmap pixels, long pngBytes)
    {
        long limit = MaxOptionalJpegBytes(pngBytes);
        if (limit == 0) return null;
        try {
            if (HasTransparentPixels(pixels)) return null;
            var candidate = Jpeg(pixels, PreferredJpegQuality);
            return candidate.Length <= limit ? candidate : null;
        } catch (Exception ex) when (ex is ExternalException or ArgumentException or NotSupportedException) {
            // The lossless payload already fits if GDI+ cannot convert this pixel format.
            return null;
        }
    }

    static unsafe bool HasTransparentPixels(Bitmap image)
    {
        var format = image.PixelFormat;
        if ((format & PixelFormat.Indexed) != 0) {
            if (image.Palette.Entries.All(color => color.A == byte.MaxValue)) return false;
        } else if (!Image.IsAlphaPixelFormat(format)) return false;

        // An alpha-capable clipboard bitmap can still contain only opaque pixels.
        var scanFormat = format == PixelFormat.Format32bppPArgb ? format : PixelFormat.Format32bppArgb;
        var data = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadOnly, scanFormat);
        try {
            const uint opaqueAlphaMask = 0xff000000;
            for (int y = 0; y < data.Height; y++) {
                var row = new ReadOnlySpan<uint>((byte*)data.Scan0 + y * data.Stride, data.Width);
                if (row.ContainsAnyExceptInRange(opaqueAlphaMask, uint.MaxValue)) return true;
            }
            return false;
        } finally { image.UnlockBits(data); }
    }

    static byte[] Jpeg(Bitmap image, long quality)
    {
        using var output = new MemoryStream();
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
        image.Save(output, JpegCodec.Value, parameters);
        return output.ToArray();
    }

    static ImageSelection Payload(byte[] bytes, string extension, string mime, string source)
        => new(bytes, "hoodwin-" + Guid.NewGuid().ToString("N") + "." + extension, mime, source);
}
