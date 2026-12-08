using System.Buffers.Binary;
using System.Windows.Media.Imaging;

// CF_DIB and CF_DIBV5 contain a packed bitmap without the BMP file header.
internal static class ClipboardDib
{
    public static Bitmap Decode(byte[] dib)
    {
        const int fileHeaderBytes = 14, infoHeaderBytes = 40, v4HeaderBytes = 108, v5HeaderBytes = 124;
        const uint rgb = 0, bitfields = 3, linkedProfile = 0x4C494E4B;
        static InvalidDataException Invalid() => UiMessage.Resource("BadClipboardBitmap").AsException(text => new InvalidDataException(text));
        if (dib.Length < infoHeaderBytes) throw Invalid();
        int Int32At(int offset) => BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(offset));
        uint UInt32At(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(offset));
        int header = Int32At(0), width = Int32At(4), signedHeight = Int32At(8);
        if (header is not (infoHeaderBytes or v4HeaderBytes or v5HeaderBytes) || header > dib.Length ||
            width <= 0 || signedHeight == int.MinValue || BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(12)) != 1) throw Invalid();
        int height = Math.Abs(signedHeight);
        ClipboardImage.CheckSize((uint)width, (uint)height);
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(14));
        uint compression = UInt32At(16), colors = UInt32At(32);
        if (bits is not (1 or 4 or 8 or 16 or 24 or 32) || compression is not (rgb or bitfields) ||
            compression == bitfields && bits is not (16 or 32) ||
            header >= v4HeaderBytes && UInt32At(56) == linkedProfile) throw Invalid();
        if (bits <= 8 && colors == 0) colors = 1u << bits;
        const int rgbMaskBytes = 3 * sizeof(uint), paletteEntryBytes = 4;
        long offset = header + (header == infoHeaderBytes && compression == bitfields ? rgbMaskBytes : 0) +
            (long)colors * paletteEntryBytes;
        const int scanlineAlignmentBits = 32;
        long stride = ((long)width * bits + scanlineAlignmentBits - 1) / scanlineAlignmentBits * sizeof(uint);
        if (header == v5HeaderBytes && UInt32At(116) != 0 && UInt32At(112) == offset)
            offset += UInt32At(116);
        if (offset + stride * height > dib.Length) throw Invalid();

        using var bmp = new MemoryStream(fileHeaderBytes + dib.Length);
        Span<byte> prefix = stackalloc byte[fileHeaderBytes];
        prefix.Clear();
        "BM"u8.CopyTo(prefix);
        BinaryPrimitives.WriteInt32LittleEndian(prefix[2..], fileHeaderBytes + dib.Length);
        BinaryPrimitives.WriteInt32LittleEndian(prefix[10..], fileHeaderBytes + (int)offset);
        bmp.Write(prefix);
        bmp.Write(dib);
        bmp.Position = 0;
        var decoder = new BmpBitmapDecoder(bmp, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        return ClipboardImage.CopyPixels(decoder.Frames[0]);
    }
}
