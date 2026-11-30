using System.Text.Json;

// Only provider-authored output items from the admitted turn reach this collection.
internal sealed class CodexResponseImages
{
    readonly Dictionary<string, ReceivedImage> images = new(StringComparer.Ordinal);
    public ReceivedImage[] Snapshot() => images.Values.ToArray();
    public bool HasImages => images.Count != 0;

    public bool Observe(JsonElement item, bool completed, int textOffset)
    {
        if (item.Field("type") != "imageGeneration" || item.Field("id") is not { Length: > 0 } id) return false;
        images.TryGetValue(id, out var previous);
        if (previous != null && (!completed || previous.State != "loading")) return false;
        var image = completed ? ReadOutput(item, id) : new(id, "loading");
        images[id] = image with { TextOffset = previous?.TextOffset ?? textOffset };
        return true;
    }

    public bool Finish()
    {
        var loading = images.Values.Where(image => image.State == "loading").ToArray();
        foreach (var image in loading) images[image.Id] = new(image.Id, "unavailable");
        return loading.Length != 0;
    }

    ReceivedImage ReadOutput(JsonElement item, string id)
    {
        try
        {
            if (item.Field("status") is "failed" or "cancelled") return new(id, "unavailable");
            if (item.Field("result") is { Length: > 0 and <= ResponseMedia.MaxBase64Characters } encoded)
                return ReceivedImage.FromBytes(id, Convert.FromBase64String(encoded));
            // savedPath belongs to this generated output. Input paths and links in prose are never opened.
            if (item.Field("savedPath") is { } path && Path.IsPathFullyQualified(path) && Path.GetPathRoot(path) is { Length: 3 } &&
                char.IsAsciiLetter(path[0]) && path[1] == ':')
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var length = file.Length;
                if (length <= ImageSelection.MaxBytes)
                {
                    var bytes = new byte[(int)length];
                    file.ReadExactly(bytes);
                    return ReceivedImage.FromBytes(id, bytes);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or FormatException or NotSupportedException
            or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        return new(id, "unavailable");
    }
}
