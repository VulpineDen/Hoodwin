using System.Buffers.Text;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

internal static class OpenClawResponseImages
{
    internal sealed record Reference(string? Source, string? Artifact = null, string? Error = null, int TextOffset = 0)
    {
        public (string? Source, string? Artifact, string? Error) Identity => (Source, Artifact, Error);
    }
    const string Unreadable = "Hoodwin could not decode the image returned by OpenClaw.";
    const string TooLarge = "This image exceeds Hoodwin’s download limit.";
    const int ReadBufferBytes = 64 * 1024;
    static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });

    internal static Reference[] References(JsonElement message, string? text)
    {
        var result = new List<Reference>();
        var seen = new HashSet<(string? Source, string? Artifact, string? Error)>();
        int textLength = 0;
        bool hasTextBlock = false;
        foreach (var block in OpenClawChannel.Items(message.Member("content")))
        {
            var item = block;
            var type = block.Field("type");
            if (type is "text" or "output_text")
            {
                if (hasTextBlock) textLength += "\n".Length;
                textLength += block.Field("text")?.Length ?? 0;
                hasTextBlock = true;
                continue;
            }
            if (type is "attachment" or "attachment_error")
            {
                item = block.Member("attachment");
                // A redacted reference can arrive without its original media type or URL.
                bool redacted = type == "attachment_error" && item.Field("kind") == "document" && item.Field("label") == "Media not attached";
                if (!redacted && item.Field("kind") != "image" && item.Field("mimeType")?.StartsWith("image/", StringComparison.Ordinal) != true) continue;
            }
            else if (type is not ("image" or "input_image" or "image_url")) continue;
            var source = item.Member("source");
            var url = item.Field("url") ?? item.Field("image_url") ?? item.Member("image_url").Field("url") ?? source.Field("url");
            if (url == null && (source.Field("data") ?? item.Field("data")) is { } data)
                url = "data:" + (source.Field("media_type") ?? item.Field("mimeType")) + ";base64," + data;
            var image = new Reference(url, item.Field("artifactId"), type == "attachment_error" ? OpenClawMediaFailure.AttachmentReason(item.Field("code")) : null, textLength);
            if (image.Error != null || seen.Add(image.Identity)) result.Add(image);
        }
        if (result.Count > 0 && text?.Contains("MEDIA:", StringComparison.Ordinal) == true)
        {
            var positions = result.Select(image => image.TextOffset).ToArray();
            var caption = GatewayImageDirectives.Extract(text, [], blockOffsets: positions);
            for (int i = 0; i < result.Count; i++)
                result[i] = result[i] with { TextOffset = Math.Min(positions[i], caption.Length) };
        }
        return [.. result];
    }

    internal static Task PublishAsync(string answer, Reference[] blocks, OpenClawChannel channel, string? messageId,
        Action<ResponseContent> update, CancellationToken token)
    {
        var paths = new List<string>();
        var offsets = new List<int>();
        var caption = GatewayImageDirectives.Extract(answer, paths, offsets);
        // The Gateway can project the same MEDIA directive as a managed attachment with a different URL.
        var images = blocks.Length == 0 ? paths.Select((path, index) => new Reference(path, TextOffset: offsets[index])).ToArray() : blocks;
        return GatewayResponseImages.PublishAsync(caption, images.Select(i => i.TextOffset).ToArray(), "openclaw", update,
            (index, id, budget) => DownloadAsync(images[index], id, channel, messageId, budget, token), token);
    }

    static async Task<ReceivedImage> DownloadAsync(Reference image, string id, OpenClawChannel channel,
        string? messageId, CancellationToken budget, CancellationToken caller)
    {
        ReceivedImage Missing(string reason) => new(id, "unavailable", UnavailableReason: reason);
        try
        {
            budget.ThrowIfCancellationRequested();
            var remaining = ImageSelection.MaxBytes;
            if (image.Error != null) return Missing(image.Error);
            var scope = channel.Scope!;
            var endpoint = new Uri(scope.AccountOrEndpoint);
            var source = image.Source;
            byte[] bytes;
            if (image.Artifact is { Length: > 0 } artifact)
            {
                var reply = await channel.Rpc.CallAsync("artifacts.download", new { agentId = scope.AgentId,
                    sessionKey = channel.SessionKey, artifactId = artifact, messageRole = "assistant", transport = "http" }, budget);
                var info = reply.Member("artifact");
                if (info.Field("id") != artifact || info.Field("type") != "image" || info.Field("sessionKey") != channel.SessionKey)
                    return Missing("OpenClaw did not confirm the image for this conversation.");
                if (info.Number("sizeBytes") > remaining) return Missing(TooLarge);
                if (reply.Field("encoding") == "base64" && reply.Field("data") is { } encoded) bytes = Decode(encoded, remaining);
                else if (reply.Field("url") is { } route && (route.StartsWith("/api/artifacts/download/", StringComparison.Ordinal)
                    || route.StartsWith("/api/chat/media/outgoing/", StringComparison.Ordinal)))
                    bytes = await GetAsync(endpoint, route, null, remaining, budget);
                else return Missing("The Gateway did not provide an image download.");
            }
            else if (source?.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) == true)
            {
                int comma = source.IndexOf(',');
                if (comma < 0 || !source.AsSpan(0, comma).EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return Missing(Unreadable);
                bytes = Decode(source[(comma + 1)..], remaining);
            }
            else if (source != null && (GatewayImageDirectives.IsImagePath(source) || source.StartsWith("media://inbound/", StringComparison.Ordinal)))
            {
                var route = "/__openclaw__/assistant-media?source=" + Uri.EscapeDataString(source) +
                    "&agentId=" + Uri.EscapeDataString(scope.AgentId!) + "&sessionKey=" + Uri.EscapeDataString(channel.SessionKey!);
                if (!string.IsNullOrEmpty(messageId)) route += "&messageId=" + Uri.EscapeDataString(messageId);
                bytes = await GetAsync(endpoint, route, channel.Access.MediaCredential(endpoint), remaining, budget, assistantMedia: true);
            }
            else if (PublicReplyImages.Address(source) is { } address) return new ReceivedImage(id, "loading") { PublicSource = address };
            else return Missing("OpenClaw did not provide a supported Gateway image reference.");
            return await Task.Run(() => ReceivedImage.FromBytes(id, bytes), budget);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested)
        { return Missing(caller.IsCancellationRequested ? "Image download cancelled." : "The OpenClaw image download timed out."); }
        catch (OpenClawMediaFailure ex) { return Missing(ex.Message); }
        catch (HttpRequestException ex) { return Missing(ex.StatusCode is { } code ? $"Image unavailable · OpenClaw HTTP {(int)code}" : "The Gateway image download failed."); }
        catch (OpenClawRefusal ex) { return Missing(ex.Message); }
        catch (InvalidDataException ex) when (ex.Message == TooLarge) { return Missing(TooLarge); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or ArgumentException or NotSupportedException
            or InvalidOperationException or System.Runtime.InteropServices.COMException or System.Security.Cryptography.CryptographicException)
        { return Missing(Unreadable); }
    }

    static byte[] Decode(string value, int limit)
    {
        if (value.Length > Base64.GetMaxEncodedToUtf8Length(limit)) throw new InvalidDataException(TooLarge);
        var bytes = Convert.FromBase64String(value);
        if (bytes.Length > limit) throw new InvalidDataException(TooLarge);
        return bytes;
    }

    static async Task<byte[]> GetAsync(Uri endpoint, string route, string? credential, int limit, CancellationToken token, bool assistantMedia = false)
    {
        var root = new UriBuilder(endpoint) { Scheme = endpoint.Scheme == "wss" ? "https" : "http", Port = endpoint.Port,
            Path = endpoint.AbsolutePath.TrimEnd('/') + "/" }.Uri;
        var address = new Uri(root, route.TrimStart('/'));
        if (!root.IsBaseOf(address)) throw new InvalidDataException("Invalid OpenClaw media route.");
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        if (credential != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode)
            throw await OpenClawMediaFailure.FromResponseAsync(Http, request, response, assistantMedia, token);
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException(TooLarge);
        using var stream = await response.Content.ReadAsStreamAsync(token);
        using var output = new MemoryStream();
        var chunk = new byte[ReadBufferBytes];
        int count;
        while ((count = await stream.ReadAsync(chunk, token)) != 0)
        {
            if (output.Length + count > limit) throw new InvalidDataException(TooLarge);
            output.Write(chunk, 0, count);
        }
        return output.ToArray();
    }
}
