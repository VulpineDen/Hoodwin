using System.Windows.Media.Imaging;

internal sealed class ResponseImage(string id, string state, byte[]? bytes = null)
{
    const int RowAlignmentBits = 32, RowAlignmentBytes = 4;
    const int RowRoundingBits = RowAlignmentBits - 1;
    int DecodeEdgePixels => ImagePixels.DecodeEdge(Id);

    public string Id { get; } = id;
    public string State { get; } = state;
    internal ImageNotice? Notice { get; init; }
    public string? UnavailableReason { get; init; }
    public byte[]? Bytes { get; private set; } = bytes;
    public string? ArchiveFile { get; init; }
    public long EncodedLength { get; init; }
    public int PixelWidth { get; private set; }
    public int PixelHeight { get; private set; }
    BitmapSource? _bitmap;
    public BitmapSource? Bitmap => _bitmap ??= Decode(Bytes);
    public BitmapSource? CachedBitmap => _bitmap;
    public long ResidentBytes => (Bytes?.LongLength ?? 0) + (_bitmap == null ? 0 : ((long)_bitmap.PixelWidth * _bitmap.Format.BitsPerPixel + RowRoundingBits) / RowAlignmentBits * RowAlignmentBytes * _bitmap.PixelHeight);
    public void ReleaseBitmap() => _bitmap = null;
    public void ReleaseResident() { Bytes = null; _bitmap = null; }
    public void Restore(byte[] data, BitmapSource decoded) { Bytes = data; _bitmap = decoded; }
    public void SetDimensions(int width, int height)
    {
        if (width < 0 || height < 0 || (long)width * height > ImageSelection.MaxImagePixels) throw UiMessage.Resource("SavedImageGeometry").AsException(text => new InvalidDataException(text));
        PixelWidth = width; PixelHeight = height;
    }
    public void Describe(byte[] data)
    {
        var size = ImagePixels.Dimensions(data);
        SetDimensions(size.Width, size.Height);
    }
    public long EstimatedDecodedBytes {
        get {
            const int EstimatedDecodedBytesPerPixel = 8;
            int edge = DecodeEdgePixels;
            double scale = Math.Min(1, (double)edge / Math.Max(1, Math.Max(PixelWidth, PixelHeight)));
            return (long)Math.Ceiling(PixelWidth * scale) * (long)Math.Ceiling(PixelHeight * scale) * EstimatedDecodedBytesPerPixel;
        }
    }
    public BitmapSource DecodeForCache(byte[] data) => Decode(data) ?? throw UiMessage.Resource("HistoryImageInvalid").AsException(text => new InvalidDataException(text));
    BitmapSource? Decode(byte[]? bytes)
    {
        if (bytes == null) return null;
        try {
            if (PixelWidth == 0) Describe(bytes);
            return ImagePixels.Decode(bytes, PixelWidth, PixelHeight, DecodeEdgePixels);
        } catch { return null; }
    }
}
