using System.Drawing.Imaging;

internal static class ManualTransportImage
{
    internal static ImageSelection FromFile(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length == 0 || file.Length > ImageSelection.MaxBytes) throw new InvalidOperationException(UiLanguage.Format("ImageLimit", ImageSelection.MaxMiB));
        string mime = file.Extension.ToLowerInvariant() switch { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp", _ => throw new InvalidOperationException(UiLanguage.Get("ImageFormats")) };
        return new(File.ReadAllBytes(path), file.Name, mime, "file");
    }
    internal static ImageSelection FromClipboard()
    {
        // Read image formats only. No text, file lists, HTML, clipboard writes, or temporary files.
        var data = Clipboard.GetDataObject();
        if (data?.GetDataPresent("PNG", false) == true) {
            var value = data.GetData("PNG", false);
            byte[]? png = value switch { MemoryStream memory => memory.ToArray(), byte[] bytes => bytes.ToArray(), _ => null };
            if (png != null) {
                Validate(png);
                return new(png, "clipboard.png", "image/png", "clipboard");
            }
        }
        using var image = Clipboard.GetImage();
        if (image == null) throw new InvalidOperationException(UiLanguage.Get("ClipboardEmpty"));
        CheckDimensions(image);
        using var output = new MemoryStream();
        image.Save(output, ImageFormat.Png);
        byte[] encoded = output.ToArray();
        Validate(encoded);
        return new(encoded, "clipboard.png", "image/png", "clipboard");
    }
    static void CheckDimensions(Image image)
    {
        if (image.Width <= 0 || image.Height <= 0 || (long)image.Width * image.Height > ImageSelection.MaxImagePixels)
            throw new InvalidOperationException(UiLanguage.Format("MegapixelLimit", ImageSelection.MaxImageMegapixels));
    }
    static void Validate(byte[] png)
    {
        if (png.Length == 0 || png.Length > ImageSelection.MaxBytes) throw new InvalidOperationException(UiLanguage.Format("ImageLimit", ImageSelection.MaxMiB));
        if (!png.AsSpan().StartsWith(ImageFileSignatures.Png)) throw new InvalidOperationException(UiLanguage.Get("BadPng"));
        using var stream = new MemoryStream(png, false);
        using var image = Image.FromStream(stream, false, true);
        CheckDimensions(image);
    }
}
