internal sealed record ImageSelection(byte[] Bytes, string Name, string Mime, string Source)
{
    public bool Resized { get; init; }
    internal const int MaxImageMegapixels = 64;
    internal const int MaxImagePixels = MaxImageMegapixels * 1_000_000;
    internal const int MaxMiB = 8;
    internal const int MaxBytes = MaxMiB * 1024 * 1024;
}
