using System.Text.Json;

// One exchange owns these encoded payloads until its final update.
internal sealed class ResponseMedia
{
    internal const int MaxBase64Characters = 12_000_000;
    internal const int MaxResponseImageBytes = 32 * 1024 * 1024;
    readonly Dictionary<string, ReceivedImage> _images = [];
    public string[] Received => _images.Values.Where(image => image.State != "loading").Select(image => image.Id).ToArray();

    public ResponseContent Read(JsonElement result, bool complete)
    {
        ReceivedImage[] current = result.TryGetProperty("images", out var media)
            ? media.EnumerateArray().Take(ResponseContent.MaxImageEntries).Select(ReadImage).ToArray() : [];
        var text = result.TryGetProperty("text", out var content) ? content.GetString() ?? "" : "";
        var markdown = result.TryGetProperty("contentFormat", out var format) && format.GetString() == "markdown";
        return new(text, current, complete, markdown);
    }

    ReceivedImage ReadImage(JsonElement item)
    {
        string id = item.GetProperty("id").GetString()!;
        if (_images.TryGetValue(id, out var previous) && previous.State != "loading") return previous;
        string state = item.GetProperty("state").GetString()!;
        if (previous?.State == state) return previous;
        return _images[id] = state == "ready" ? ReadPixels(id, item) : new(id, state);
    }

    ReceivedImage ReadPixels(string id, JsonElement item)
    {
        if (!item.TryGetProperty("data", out var data) || data.GetString() is not { } encoded || encoded.Length > MaxBase64Characters)
            return new(id, "unavailable");
        try
        {
            var bytes = Convert.FromBase64String(encoded);
            return Decode(id, bytes, _images.Values.Sum(image => (long)(image.Bytes?.Length ?? 0)));
        }
        catch (Exception)
        {
            // Invalid media settles independently of the text and other images.
            return new(id, "unavailable");
        }
    }

    internal static ReceivedImage Decode(string id, byte[] bytes, long used)
    {
        if (bytes.Length > ImageSelection.MaxBytes || used + bytes.Length > MaxResponseImageBytes)
            return new(id, "unavailable");
        var size = ImagePixels.Dimensions(bytes);
        _ = ImagePixels.Decode(bytes, size.Width, size.Height, ImagePixels.DecodeEdge(id));
        return new(id, "ready", bytes, size.Width, size.Height);
    }
}
