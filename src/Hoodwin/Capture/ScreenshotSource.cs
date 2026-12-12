// One bounded, memory-only source per draft. No corrected-image cache or disk copy.
internal sealed class ScreenshotSource
{
    readonly ImageSelection? sdr;
    readonly HdrFrame? hdr;
    readonly string label;
    internal ScreenshotSource(ImageSelection sdr, string label = "game") { this.sdr = sdr; this.label = label; }
    internal ScreenshotSource(HdrFrame hdr, string label = "game") { this.hdr = hdr; this.label = label; }
    internal bool IsHdr => hdr != null;
    internal ImageSelection Render(bool correction, bool selection = false, int maxBytes = ImageSelection.MaxBytes, bool compress = true)
    {
        if (selection && sdr != null) return sdr;
        using var stream = sdr == null ? null : new MemoryStream(sdr.Bytes, false);
        using var pixels = hdr != null ? hdr.Render(correction) : new Bitmap(stream!);
        return selection ? ScreenshotEncoding.SelectionSource(pixels) : ScreenshotEncoding.Encode(pixels, label, maxBytes, compress);
    }
    internal ScreenshotSource Crop(Rectangle rect)
    {
        if (rect.Width < RegionDrag.MinimumEdgePixels || rect.Height < RegionDrag.MinimumEdgePixels)
            throw UiMessage.Resource("InvalidRegion").AsException(text => new ArgumentException(text, nameof(rect)));
        if (hdr != null) return new(hdr.Crop(rect), "region");
        using var stream = new MemoryStream(sdr!.Bytes, false);
        using var pixels = new Bitmap(stream);
        if (!new Rectangle(Point.Empty, pixels.Size).Contains(rect))
            throw UiMessage.Resource("InvalidRegion").AsException(text => new ArgumentException(text, nameof(rect)));
        using var crop = pixels.Clone(rect, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        return new(ScreenshotEncoding.SelectionSource(crop), "region");
    }
}
