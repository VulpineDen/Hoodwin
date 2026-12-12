using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Hoodwin.Localization;

internal static class GatewayFrameChecks
{
    static async Task<WebSocket> Message(WebSocketMessageType type, byte[] bytes)
    {
        using var encoded = new MemoryStream();
        using (var sender = WebSocket.CreateFromStream(encoded, true, null, Timeout.InfiniteTimeSpan))
        {
            if (type == WebSocketMessageType.Close)
                await sender.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
            else
            {
                // Split a multibyte UTF-8 scalar across two genuine WebSocket fragments.
                var middle = Array.FindIndex(bytes, b => b >= 128) + 1;
                await sender.SendAsync(bytes.AsMemory(0, middle), type, false, CancellationToken.None);
                await sender.SendAsync(bytes.AsMemory(middle), type, true, CancellationToken.None);
            }
        }
        return WebSocket.CreateFromStream(new MemoryStream(encoded.ToArray()), false, null, Timeout.InfiniteTimeSpan);
    }

    internal static async Task RunAsync(Action<string, bool> check)
    {
        var payload = Encoding.UTF8.GetBytes("""{"text":"猫","number":42,"flag":true}""");
        var buffer = new byte[7];
        using (var valid = await Message(WebSocketMessageType.Text, payload))
        {
            var read = await WebSocketMessage.ReadAsync(valid, buffer, payload.Length, "HermesBadSocket", CancellationToken.None);
            using var json = read.Document;
            var root = json.RootElement;
            check("Fragmented UTF-8 JSON at the exact byte limit preserves its character and byte count",
                read.ByteCount == payload.Length && root.Field("text") == "猫");
            check("Shared JSON access preserves integer, flag, missing member and wrong type behavior",
                root.Number("number") == 42 && root.Flag("flag") && root.Number("text") == null &&
                root.Field("number") == null && !root.Flag("number") &&
                root.Member("missing").ValueKind == JsonValueKind.Undefined && root.Member("text").Field("missing") == null);
        }
        foreach (var type in new[] { WebSocketMessageType.Text, WebSocketMessageType.Binary, WebSocketMessageType.Close })
        {
            using var source = await Message(type, payload);
            try
            {
                var frame = await WebSocketMessage.ReadAsync(source, buffer,
                    type == WebSocketMessageType.Text ? payload.Length - 1 : payload.Length, "ClawBadFrame", CancellationToken.None);
                frame.Document.Dispose();
                check("Reject " + type, false);
            }
            catch (IOException ex)
            {
                check("Rejected " + type + " with the provider's frame diagnostic", ex.Message == UiLanguage.Get("ClawBadFrame"));
            }
        }
        using var cancelled = await Message(WebSocketMessageType.Text, payload);
        try
        {
            var frame = await WebSocketMessage.ReadAsync(cancelled, buffer, payload.Length, "HermesBadSocket", new CancellationToken(true));
            frame.Document.Dispose();
            check("Cancelled socket read", false);
        }
        catch (OperationCanceledException) { check("Socket read cancellation remains distinguishable from a bad frame", true); }
    }
}
