using System.Windows.Media.Imaging;

internal static class ImagePixels
{
    const int SentDecodeEdgePixels = 1024;
    const int ReceivedDecodeEdgePixels = 1536;

    internal static int DecodeEdge(string imageId) => imageId == "sent" ? SentDecodeEdgePixels : ReceivedDecodeEdgePixels;

    internal static Size Dimensions(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, false);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0 || (long)frame.PixelWidth * frame.PixelHeight > ImageSelection.MaxImagePixels)
                throw UiMessage.Resource("HistoryImageDim").AsException(text => new InvalidDataException(text));
            return new(frame.PixelWidth, frame.PixelHeight);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or NotSupportedException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            throw UiMessage.Resource("HistoryImageMeta").AsException(text => new InvalidDataException(text, ex));
        }
    }

    internal static BitmapSource Decode(byte[] bytes, int width, int height, int edge)
    {
        using var stream = new MemoryStream(bytes, false);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        if (Math.Max(width, height) > edge)
        {
            if (width >= height) image.DecodePixelWidth = edge;
            else image.DecodePixelHeight = edge;
        }
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
