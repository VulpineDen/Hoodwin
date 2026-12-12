using System.Net.WebSockets;
using System.Text.Json;

internal static class WebSocketMessage
{
    internal static async Task<(JsonDocument Document, int ByteCount)> ReadAsync(WebSocket socket,
        byte[] buffer, int limitBytes, string invalidFrameResource, CancellationToken token)
    {
        using var frame = new MemoryStream();
        ValueWebSocketReceiveResult part;
        do
        {
            part = await socket.ReceiveAsync(buffer.AsMemory(), token);
            if (part.MessageType != WebSocketMessageType.Text || frame.Length + part.Count > limitBytes)
                throw UiMessage.Resource(invalidFrameResource).AsException(text => new IOException(text));
            frame.Write(buffer, 0, part.Count);
        } while (!part.EndOfMessage);

        int byteCount = checked((int)frame.Length);
        return (JsonDocument.Parse(frame.GetBuffer().AsMemory(0, byteCount)), byteCount);
    }
}
