using System.Buffers.Binary;
using System.Windows.Media.Imaging;
using W = System.Windows;

internal static class ClipboardHistoryChecks
{
    internal static async Task RunAsync(ChatOverlay window, ComposerText composer, Func<int> readCount,
        Func<ImageSelection?> attachment, Action<string, bool> check)
    {
        int reads = readCount();
        string comment = composer.Text;
        var bitmap = new W.DataObject();
        bitmap.SetData("PNG", new MemoryStream([0, 1]), false);
        bitmap.SetData(W.DataFormats.Dib, new MemoryStream(PackedDib(false)), false);
        var v5 = new W.DataObject();
        string v5Name = W.DataFormats.GetDataFormat(17).Name;
        v5.SetData(v5Name, new MemoryStream(PackedDib(true)), false);
        async Task CheckSelection(W.DataObject selected, string format, bool alpha, string name)
        {
            var before = attachment();
            var paste = new W.DataObjectPastingEventArgs(selected, false, format);
            composer.RaiseEvent(paste);
            await window.PasteOperation;
            var image = attachment();
            bool matches = false;
            if (image != null && !ReferenceEquals(before, image)) {
                using var stream = new MemoryStream(image.Bytes);
                using var decoded = new Bitmap(stream);
                matches = decoded.Size == new Size(3, 2) &&
                    decoded.GetPixel(0, 0).ToArgb() == Color.FromArgb(alpha ? 128 : 255, 255, 0, 0).ToArgb() &&
                    decoded.GetPixel(2, 1).ToArgb() == Color.Blue.ToArgb();
            }
            check(name, matches && paste.CommandCancelled && composer.Text == comment && readCount() == reads);
        }
        await CheckSelection(bitmap, W.DataFormats.Dib, false, "selected padded bottom-up DIB replaces the image even with an unreadable PNG");
        await CheckSelection(v5, v5Name, true, "selected top-down DIBV5 preserves alpha, row order and the typed draft");
        using var sample = new Bitmap(3, 2);
        sample.SetPixel(0, 0, Color.Red); sample.SetPixel(2, 1, Color.Blue);
        using var encoded = new MemoryStream();
        sample.Save(encoded, System.Drawing.Imaging.ImageFormat.Png);
        var mime = new W.DataObject();
        mime.SetData("image/png", encoded, false);
        await CheckSelection(mime, "image/png", false, "selected image/png stream is read from its beginning");
        encoded.Position = 0;
        var source = System.Windows.Media.Imaging.BitmapFrame.Create(encoded,
            System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        var standard = new W.DataObject();
        standard.SetImage(source);
        await CheckSelection(standard, W.DataFormats.Bitmap, false, "standard bitmap selection works without an explicit PNG or DIB stream");
        var foreign = new System.Windows.Forms.DataObject();
        foreign.SetData(System.Windows.Forms.DataFormats.Dib, false, new MemoryStream(PackedDib(false)));
        var ole = new W.DataObject(foreign);
        await CheckSelection(ole, W.DataFormats.Dib, false, "WPF reads a packed DIB from an external OLE data object");
        var foreignBitmap = new System.Windows.Forms.DataObject();
        foreignBitmap.SetImage(sample);
        await CheckSelection(new W.DataObject(foreignBitmap), W.DataFormats.Bitmap, false, "WPF reads a bitmap supplied by a Windows Forms source");
    }

    internal static async Task CheckUploadLimitAsync(ChatOverlay window, ComposerText composer,
        Action<W.IDataObject> setClipboard, Func<ImageSelection?> attachment, SetupController controller, Action<string, bool> check)
    {
        const int width = 2048, height = 1536, stride = width * 3;
        var noise = new byte[height * stride];
        new Random(1234).NextBytes(noise);
        var pixels = BitmapSource.Create(width, height, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null, noise, stride);
        int budget = controller.DraftImageBudget;
        var smaller = new W.DataObject();
        smaller.SetImage(new CroppedBitmap(pixels, new W.Int32Rect(0, 0, 800, 600)));
        setClipboard(smaller);
        window.TryPasteImage();
        await window.PasteOperation;
        var optionalJpeg = attachment()!;
        controller.SetCompressImagesBeforeSending(false);
        composer.RaiseEvent(new W.DataObjectPastingEventArgs(smaller, false, W.DataFormats.Bitmap));
        await window.PasteOperation;
        var lossless = attachment()!;
        check("opaque clipboard bitmap uses optional JPEG and the next history paste honors a live opt-out",
            optionalJpeg.Mime == "image/jpeg" && lossless.Mime == "image/png" && lossless.Bytes.Length > 512 * 1024 &&
            lossless.Bytes.Length <= budget && optionalJpeg.Bytes.Length <= lossless.Bytes.Length * .75);
        using var png = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(pixels));
        encoder.Save(png);
        check($"large source PNG is {png.Length} bytes against an {budget}-byte send limit", png.Length > budget);

        void CheckJpeg(string route, ImageSelection? previous)
        {
            var image = attachment()!;
            using var stream = new MemoryStream(image.Bytes);
            using var decoded = new Bitmap(stream);
            check($"{route} produced a full-resolution JPEG of {image.Bytes.Length} bytes",
                !ReferenceEquals(image, previous) && image.Bytes.Length <= budget && image.Mime == "image/jpeg" &&
                image.Name.EndsWith(".jpg") && decoded.RawFormat.Guid == System.Drawing.Imaging.ImageFormat.Jpeg.Guid &&
                !image.Resized && decoded.Size == new Size(width, height));
        }

        var initial = attachment();
        var direct = new W.DataObject();
        direct.SetData("PNG", png, false);
        setClipboard(direct);
        check("Ctrl+V accepts the oversized source", window.TryPasteImage());
        await window.PasteOperation;
        CheckJpeg("Ctrl+V", initial);

        var first = attachment();
        var selected = new W.DataObject();
        selected.SetImage(pixels);
        composer.RaiseEvent(new W.DataObjectPastingEventArgs(selected, false, W.DataFormats.Bitmap));
        await window.PasteOperation;
        CheckJpeg("History bitmap selection", first);
        controller.SetCompressImagesBeforeSending(true);
    }

    static byte[] PackedDib(bool v5)
    {
        const int width = 3, height = 2, stride = 12;
        int header = v5 ? 124 : 40;
        byte[] dib = new byte[header + stride * height];
        void Write32(int field, int value) => BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(field), value);
        Write32(0, header); Write32(4, width); Write32(8, v5 ? -height : height);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14), (ushort)(v5 ? 32 : 24));
        Write32(20, stride * height);
        if (v5) {
            Write32(16, 3); Write32(40, 0xff0000); Write32(44, 0xff00); Write32(48, 0xff);
            Write32(52, unchecked((int)0xff000000)); Write32(56, 0x73524742);
        }
        for (int y = 0; y < height; y++) {
            int row = header + (v5 ? y : height - y - 1) * stride;
            for (int x = 0; x < width; x++) {
                int pixel = row + x * (v5 ? 4 : 3);
                dib[pixel + (y == 0 ? 2 : 0)] = 255;
                if (v5) dib[pixel + 3] = y == 0 ? (byte)128 : (byte)255;
            }
        }
        return dib;
    }
}
