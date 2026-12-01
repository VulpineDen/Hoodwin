using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

// Selection pixels and upload payloads have different lifetimes and limits.
internal static class ScreenshotEncoding
{
    internal static ImageSelection SelectionSource(Bitmap pixels)
    {
        // Lossless, uncompressed memory only. The 8 MiB upload limit does not apply
        // before the user chooses a rectangle; capture's 64 MP bound still applies.
        using var output = new MemoryStream(); pixels.Save(output, ImageFormat.Bmp);
        return new(output.ToArray(), "selection.bmp", "image/bmp", "selection");
    }

    internal static ImageSelection Encode(Bitmap pixels, string source, int maxBytes = ImageSelection.MaxBytes)
    {
        if (maxBytes <= 0) throw new IOException("This connection has no room for an image in the draft.");
        using (var png = new MemoryStream()) {
            pixels.Save(png, ImageFormat.Png);
            if (png.Length <= maxBytes) return Payload(png.ToArray(), "png", "image/png", source);
        }
        var codec = ImageCodecInfo.GetImageEncoders().Single(c => c.FormatID == ImageFormat.Jpeg.Guid);
        byte[] Jpeg(Bitmap image, long quality) {
            using var output = new MemoryStream();
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
            image.Save(output, codec, parameters);
            return output.ToArray();
        }
        byte[] bytes = [];
        ReadOnlySpan<long> fullResolutionJpegQualities = [90, 80, 70];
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
    static ImageSelection Payload(byte[] bytes, string extension, string mime, string source)
        => new(bytes, "gamefox-" + Guid.NewGuid().ToString("N") + "." + extension, mime, source);
}
