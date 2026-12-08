using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Serialization;

internal sealed class HermesRefusal(string method, string reason) : LocalizedIOException(UiMessage.Resource("DeniedMethod", "Hermes", method, reason))
{
    public string Reason { get; } = reason;
}

internal static class HermesJson
{
    public static JsonElement Member(this JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) ? field : default;
    public static long? Number(this JsonElement value, string key) =>
        value.Member(key) is { ValueKind: JsonValueKind.Number } field && field.TryGetInt64(out var n) ? n : null;
    public static bool Flag(this JsonElement value, string key) => value.Member(key).ValueKind == JsonValueKind.True;
}

// One reader per socket. Dispatch on the controller's synchronization context in wire order.
internal sealed class HermesRpc : IDisposable
{
    const int ReceiveChunkBytes = 16 * 1024, MaxFrameBytes = 16 * 1024 * 1024;
    const int MaxReasonCodeCharacters = 80;
    static readonly JsonSerializerOptions Wire = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    readonly ClientWebSocket socket;
    readonly CancellationTokenSource lifetime = new();
    readonly Dictionary<long, TaskCompletionSource<JsonElement>> calls = [];
    readonly TaskCompletionSource<JsonElement> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly SemaphoreSlim writer = new(1);
    long next;
    public bool Closed { get; private set; }
    public event Action<JsonElement, int>? Event;
    public event Action? Ended;

    public HermesRpc(ClientWebSocket socket)
    {
        this.socket = socket;
        _ = ReceiveAsync();
    }
    public async Task<JsonElement> DescribeAsync(CancellationToken token)
    {
        var hello = await ready.Task.WaitAsync(token);
        if (!hello.Flag("session_authority")) throw UiMessage.Resource("HermesAuthority").AsException(text => new IOException(text));
        var description = await CallAsync("runtime.describe", new { }, token);
        var capabilities = description.Member("capabilities");
        var sources = description.Member("session_create").Member("sources");
        string[] required = ["durable-admission-v1", "event-replay-v1", "session-list-picker-v1", "session-list-cursor-v1", "local-cli-create-v1"];
        if (capabilities.ValueKind != JsonValueKind.Array || sources.ValueKind != JsonValueKind.Array ||
            required.Except(capabilities.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString())).Any() ||
            !sources.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.GetString() == "gui"))
            throw UiMessage.Resource("HermesCapabilities").AsException(text => new IOException(text));
        return description;
    }

    public async Task<JsonElement> CallAsync(string method, object parameters, CancellationToken token)
    {
        if (Closed) throw UiMessage.Resource("HermesClosed").AsException(text => new IOException(text));
        var id = ++next;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id, method, @params = parameters }, Wire);
        var pending = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        calls.Add(id, pending);
        try
        {
            await writer.WaitAsync(token);
            try { await socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, token); }
            finally { writer.Release(); }
            var reply = await pending.Task.WaitAsync(token);
            if (reply.Member("error") is { ValueKind: JsonValueKind.Object } error)
            {
                var reason = error.Member("data").Field("reason");
                // Errors can contain prompts or authentication details. Only present protocol reason codes.
                throw new HermesRefusal(method, reason is { Length: > 0 and <= MaxReasonCodeCharacters } && reason.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? reason : "request_rejected");
            }
            return reply.GetProperty("result");
        }
        finally { calls.Remove(id); }
    }

    async Task ReceiveAsync()
    {
        var chunk = new byte[ReceiveChunkBytes];
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                using var frame = new MemoryStream();
                ValueWebSocketReceiveResult part;
                do
                {
                    part = await socket.ReceiveAsync(chunk.AsMemory(), lifetime.Token);
                    if (part.MessageType != WebSocketMessageType.Text || frame.Length + part.Count > MaxFrameBytes)
                        throw UiMessage.Resource("HermesBadSocket").AsException(text => new IOException(text));
                    frame.Write(chunk, 0, part.Count);
                } while (!part.EndOfMessage);
                using var document = JsonDocument.Parse(frame.GetBuffer().AsMemory(0, (int)frame.Length));
                var data = document.RootElement;
                if (data.Field("method") == "event")
                {
                    var ev = data.GetProperty("params");
                    if (ev.Field("type") == "gateway.ready") ready.TrySetResult(ev.GetProperty("payload").Clone());
                    else Event?.Invoke(ev, (int)frame.Length);
                }
                else if (data.Number("id") is long id && calls.TryGetValue(id, out var call))
                    call.TrySetResult(data.Clone());
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException or JsonException or InvalidOperationException or KeyNotFoundException) { }
        finally
        {
            Closed = true;
            var error = UiMessage.Resource("HermesEnded").AsException(text => new IOException(text));
            ready.TrySetException(error);
            foreach (var pending in calls.Values) pending.TrySetException(error);
            Ended?.Invoke();
        }
    }
    public void Dispose()
    {
        Closed = true;
        lifetime.Cancel();
        socket.Dispose();
        lifetime.Dispose();
    }
}
