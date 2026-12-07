using System.Text.Json;

// Track the native image IDs acknowledged during one WebView exchange.
internal sealed class ResponseMedia
{
    internal const int MaxBase64Characters = 12_000_000;
    readonly Dictionary<string, ReceivedImage> _images = [];
    string? _frame;
    public string[] Received => _images.Values.Where(image => image.State != "loading").Select(image => image.Id).ToArray();

    public ResponseContent Read(JsonElement result, bool complete)
    {
        ReceivedImage[] current = result.TryGetProperty("images", out var media)
            ? media.EnumerateArray().Select(ReadImage).ToArray() : [];
        var text = result.TryGetProperty("text", out var content) ? content.GetString() ?? "" : "";
        var markdown = result.TryGetProperty("contentFormat", out var format) && format.GetString() == "markdown";
        // The page samples its current indicator on every poll. Losing that indicator
        // may clear it, without retiring writing inferred from a new answer fragment.
        const string indicator = "web-indicator";
        var activity = result.Field("activity") switch {
            "thinking" => AgentActivity.Thinking, "analysis" => AgentActivity.Analyzing,
            "search" => AgentActivity.SearchingWeb, "image" => AgentActivity.GeneratingImage,
            _ => AgentActivity.Waiting
        };
        return new(text, current, complete, markdown) { Activity = new(activity, indicator) };
    }

    ReceivedImage ReadImage(JsonElement item)
    {
        string id = item.GetProperty("id").GetString()!;
        if (_images.TryGetValue(id, out var previous) && previous.State != "loading") return previous;
        string state = item.GetProperty("state").GetString()!;
        if (previous?.State == state) return previous;
        return _images[id] = state switch {
            "ready" => ReadPixels(id, item),
            "loading" => new(id, "loading"),
            "external" when item.TryGetProperty("publicUrl", out var url) && PublicReplyImages.Address(url.GetString()) is { } address
                => new(id, state) { PublicSource = address },
            _ => new(id, "unavailable")
        };
    }

    internal static ReceivedImage ReadPixels(string id, JsonElement item)
    {
        if (!item.TryGetProperty("data", out var data) || data.GetString() is not { } encoded || encoded.Length > MaxBase64Characters)
            return new(id, "unavailable");
        try
        {
            var bytes = Convert.FromBase64String(encoded);
            return ReceivedImage.FromBytes(id, bytes);
        }
        catch (Exception)
        {
            // Invalid media settles independently of the text and other images.
            return new(id, "unavailable");
        }
    }

    // Read only the specific, rendered resource confirmed by the active exchange.
    public async Task<ReceivedImage> ReadBrowserResourceAsync(Microsoft.Web.WebView2.Core.CoreWebView2 core,
        string chat, ReceivedImage image, CancellationToken token)
    {
        var missing = new ReceivedImage(image.Id, "unavailable");
        if (ChatGptProvider.ParseId(core.Source) != chat) return missing;
        if (_frame == null)
        {
            await core.CallDevToolsProtocolMethodAsync("Page.enable", "{}").WaitAsync(token);
            using var tree = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getFrameTree", "{}").WaitAsync(token));
            var frame = tree.RootElement.GetProperty("frameTree").GetProperty("frame");
            if (ChatGptProvider.ParseId(frame.GetProperty("url").GetString()!) != chat) return missing;
            _frame = frame.GetProperty("id").GetString();
        }
        // The resource key uses the browser's original escapes and excludes the DOM fragment.
        var source = image.PublicSource!.OriginalString;
        var fragment = source.IndexOf('#');
        var args = JsonSerializer.Serialize(new { frameId = _frame, url = fragment < 0 ? source : source[..fragment] });
        using var resource = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getResourceContent", args).WaitAsync(token));
        var body = resource.RootElement;
        if (ChatGptProvider.ParseId(core.Source) != chat || !body.TryGetProperty("base64Encoded", out var base64) ||
            base64.ValueKind != JsonValueKind.True || !body.TryGetProperty("content", out var content) ||
            content.GetString() is not { Length: > 0 and <= MaxBase64Characters } encoded) return missing;
        return await Task.Run(() => ReceivedImage.FromBytes(image.Id, Convert.FromBase64String(encoded)), token);
    }
}
