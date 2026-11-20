using System.Buffers.Binary;

// Called only for an explicit composer paste. Never inspect file lists or HTML.
internal static class ClipboardImage
{
    internal static bool ContainsImage(IDataObject? data) => data != null &&
        (data.GetDataPresent("PNG", false) || data.GetDataPresent(DataFormats.Bitmap, true));

    internal static Bitmap ReadPixels(IDataObject data)
    {
        if (data.GetDataPresent("PNG", false)) {
            var value = data.GetData("PNG", false);
            const int maxSourceBytes = 256 * 1024 * 1024;
            byte[] bytes = value switch {
                byte[] b when b.Length <= maxSourceBytes => b,
                MemoryStream s when s.Length <= maxSourceBytes => s.ToArray(),
                _ => throw new InvalidDataException("The clipboard image could not be read.")
            };
            // Bound dimensions before invoking an image decoder.
            const int chunkTypeOffset = 12, widthOffset = 16, heightOffset = 20;
            if (bytes.Length < heightOffset + sizeof(uint) || !bytes.AsSpan().StartsWith(ImageFileSignatures.Png) ||
                !bytes.AsSpan(chunkTypeOffset).StartsWith("IHDR"u8)) throw new InvalidDataException("The clipboard image is damaged.");
            CheckSize(BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(widthOffset)), BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(heightOffset)));
            using var stream = new MemoryStream(bytes, false);
            using var decoded = Image.FromStream(stream, false, true);
            CheckSize((uint)decoded.Width, (uint)decoded.Height);
            return new Bitmap(decoded);
        }
        using var image = data.GetData(DataFormats.Bitmap, true) as Image;
        if (image == null) throw new InvalidDataException("The clipboard image could not be read.");
        CheckSize((uint)image.Width, (uint)image.Height);
        return new Bitmap(image);
    }
    static void CheckSize(uint width, uint height)
    {
        if (width == 0 || height == 0 || (ulong)width * height > ImageSelection.MaxImagePixels)
            throw new InvalidDataException($"The clipboard image exceeds the {ImageSelection.MaxImageMegapixels} million pixel limit.");
    }
}
