using System.Drawing.Imaging;
using System.Runtime.InteropServices;

internal static class ImageCompressionChecks
{
    internal static void Run(Bitmap noisy, Action<string, bool> check)
    {
        const int halfMiB = 512 * 1024;
        check("PNGs up to exactly 512 KiB skip the JPEG trial", ScreenshotEncoding.MaxOptionalJpegBytes(halfMiB) == 0 &&
            ScreenshotEncoding.MaxOptionalJpegBytes(halfMiB + 1) == 393216);
        check("exactly 25 percent savings qualifies, rounding the byte budget down", ScreenshotEncoding.MaxOptionalJpegBytes(800000) == 600000 &&
            ScreenshotEncoding.MaxOptionalJpegBytes(800001) == 600000);

        using var sample = noisy.Clone(new Rectangle(0, 0, 1024, 768), PixelFormat.Format24bppRgb);
        var source = new ScreenshotSource(ScreenshotEncoding.SelectionSource(sample));
        var png = source.Render(false, compress: false);
        var jpeg = source.Render(false);
        using var expected = new MemoryStream();
        using var quality = new EncoderParameters(1);
        quality.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
        sample.Save(expected, ImageCodecInfo.GetImageEncoders().Single(c => c.FormatID == ImageFormat.Jpeg.Guid), quality);
        check("full-frame capture uses genuine quality-90 JPEG when it saves at least 25 percent at original resolution",
            png.Mime == "image/png" && png.Bytes.Length > halfMiB && png.Bytes.Length <= 8 * 1024 * 1024 &&
            jpeg.Mime == "image/jpeg" && jpeg.Name.EndsWith(".jpg") && !jpeg.Resized &&
            jpeg.Bytes.Length <= png.Bytes.Length * .75 && jpeg.Bytes.AsSpan().SequenceEqual(expected.ToArray()));
        var region = source.Crop(new Rectangle(15, 20, 800, 600));
        check("region attachment uses the same preference and keeps original selection pixels",
            region.Render(false).Mime == "image/jpeg" && region.Render(false, compress: false).Mime == "image/png" &&
            source.Render(false, selection: true).Mime == "image/bmp");

        using var alpha = new Bitmap(sample);
        alpha.SetPixel(alpha.Width - 1, alpha.Height - 1, Color.FromArgb(254, 10, 20, 30));
        var preserved = ScreenshotEncoding.Encode(alpha, "clipboard");
        using var stream = new MemoryStream(preserved.Bytes);
        using var decoded = new Bitmap(stream);
        check("even one partially transparent pixel keeps the in-budget large image in PNG", preserved.Mime == "image/png" &&
            preserved.Bytes.Length > halfMiB && decoded.GetPixel(alpha.Width - 1, alpha.Height - 1).A == 254);
        check("a lower connection limit takes precedence over transparency and the disabled preference",
            ScreenshotEncoding.Encode(alpha, "clipboard", halfMiB, compress: false) is { Mime: "image/jpeg", Bytes.Length: <= halfMiB });

        // Random black/white detail compresses well in a lossless palette, poorly in JPEG.
        using var indexed = new Bitmap(2560, 2048, PixelFormat.Format1bppIndexed);
        var data = indexed.LockBits(new Rectangle(Point.Empty, indexed.Size), ImageLockMode.WriteOnly, indexed.PixelFormat);
        try {
            var bits = new byte[data.Stride * indexed.Height];
            new Random(11).NextBytes(bits);
            Marshal.Copy(bits, 0, data.Scan0, bits.Length);
        } finally { indexed.UnlockBits(data); }
        var detailed = ScreenshotEncoding.Encode(indexed, "fixture");
        check("a large opaque PNG is retained when JPEG offers insufficient savings", detailed.Mime == "image/png" &&
            detailed.Bytes.Length > halfMiB && detailed.Bytes.Length <= 8 * 1024 * 1024);
    }
}
