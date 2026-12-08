using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using W = System.Windows;

// Called only for an explicit composer paste. Never inspect file lists or HTML.
internal static class ClipboardImage
{
    const int MaxSourceBytes = 256 * 1024 * 1024;
    const int CfDibV5 = 17;
    static readonly string DibV5 = W.DataFormats.GetDataFormat(CfDibV5).Name;
    static readonly string[] Formats = ["PNG", "image/png", DibV5, W.DataFormats.Dib, W.DataFormats.Bitmap];
    internal static bool ContainsImage(W.IDataObject? data) => data != null &&
        Formats.Any(format => data.GetDataPresent(format, format == W.DataFormats.Bitmap));

    internal sealed class UnavailableException() : IOException(UiLanguage.Get("ClipboardBusy"));

    internal static Bitmap ReadPixels(W.IDataObject data)
    {
        Exception? invalid = null;
        foreach (var format in Formats) {
            bool bitmap = format == W.DataFormats.Bitmap;
            try {
                if (!data.GetDataPresent(format, bitmap)) continue;
                if (bitmap) {
                    var image = ReadBitmap(data);
                    if (image != null) return image;
                    continue;
                }
                var bytes = ReadBytes(data, format);
                if (bytes != null)
                    return format == DibV5 || format == W.DataFormats.Dib ? ClipboardDib.Decode(bytes) : DecodePng(bytes);
            } catch (Exception ex) when (ex is InvalidDataException or ArgumentException or FormatException or NotSupportedException) {
                invalid ??= ex;
            } catch (ExternalException) {
                // A delayed OLE representation may be unavailable while another is already readable.
            }
        }
        throw invalid ?? new UnavailableException();
    }

    static Bitmap? ReadBitmap(W.IDataObject data)
    {
        object? image;
        if (data is W.ITypedDataObject typed) {
            // Both desktop frameworks accept Bitmap. A WPF source may supply BitmapSource instead.
            if (typed.TryGetData<Bitmap>(W.DataFormats.Bitmap, true, out var bitmap)) image = bitmap;
            else if (typed.TryGetData<BitmapSource>(W.DataFormats.Bitmap, true, out var source)) return CopyPixels(source);
            else return null;
        } else image = data.GetData(W.DataFormats.Bitmap, true);
        if (image is BitmapSource pixels) return CopyPixels(pixels);
        if (image is not Bitmap drawing) return null;
        CheckSize((uint)drawing.Width, (uint)drawing.Height);
        return new Bitmap(drawing);
    }

    static byte[]? ReadBytes(W.IDataObject data, string format)
    {
        object? value;
        if (data is W.ITypedDataObject typed) {
            if (typed.TryGetData<MemoryStream>(format, false, out var stream)) value = stream;
            else if (typed.TryGetData<byte[]>(format, false, out var bytes)) value = bytes;
            else if (typed.TryGetData<Stream>(format, false, out var otherStream)) value = otherStream;
            else return null;
        } else value = data.GetData(format, false);
        if (value is byte[] array) {
            if (array.Length > MaxSourceBytes) throw UiMessage.Resource("ClipboardLarge").AsException(text => new InvalidDataException(text));
            return array;
        }
        if (value is Stream source) {
            if (source.CanSeek) {
                if (source.Length > MaxSourceBytes) throw UiMessage.Resource("ClipboardLarge").AsException(text => new InvalidDataException(text));
                if (source is MemoryStream memory) return memory.ToArray();
                source.Position = 0;
            }
            const int copyChunkBytes = 81920;
            var chunk = new byte[copyChunkBytes];
            using var output = new MemoryStream();
            int count;
            while ((count = source.Read(chunk)) > 0) {
                if (output.Length + count > MaxSourceBytes) throw UiMessage.Resource("ClipboardLarge").AsException(text => new InvalidDataException(text));
                output.Write(chunk, 0, count);
            }
            return output.ToArray();
        }
        return null;
    }

    static Bitmap DecodePng(byte[] bytes)
    {
        const int chunkTypeOffset = 12, widthOffset = 16, heightOffset = 20;
        if (bytes.Length < heightOffset + sizeof(uint) || !bytes.AsSpan().StartsWith(ImageFileSignatures.Png) ||
            !bytes.AsSpan(chunkTypeOffset).StartsWith("IHDR"u8)) throw UiMessage.Resource("ClipboardDamaged").AsException(text => new InvalidDataException(text));
        CheckSize(BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(widthOffset)), BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(heightOffset)));
        using var stream = new MemoryStream(bytes, false);
        using var decoded = Image.FromStream(stream, false, true);
        CheckSize((uint)decoded.Width, (uint)decoded.Height);
        return new Bitmap(decoded);
    }
    internal static void CheckSize(uint width, uint height)
    {
        if (width == 0 || height == 0 || (ulong)width * height > ImageSelection.MaxImagePixels)
            throw UiMessage.Resource("ClipPixels", ImageSelection.MaxImageMegapixels).AsException(text => new InvalidDataException(text));
    }

    internal static Bitmap CopyPixels(BitmapSource image)
    {
        int width = image.PixelWidth, height = image.PixelHeight;
        CheckSize((uint)width, (uint)height);
        var pixels = new FormatConvertedBitmap(image, System.Windows.Media.PixelFormats.Pbgra32, null, 0);
        var result = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        try {
            var destination = result.LockBits(new Rectangle(0, 0, width, height), System.Drawing.Imaging.ImageLockMode.WriteOnly, result.PixelFormat);
            try { pixels.CopyPixels(W.Int32Rect.Empty, destination.Scan0, checked(destination.Stride * height), destination.Stride); }
            finally { result.UnlockBits(destination); }
            return result;
        } catch { result.Dispose(); throw; }
    }
}
