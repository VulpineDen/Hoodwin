using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Serialization;

internal sealed class OpenClawRefusal(string method, string code, string? detail)
    : LocalizedIOException(UiMessage.Resource("DeniedMethod", "OpenClaw", method, detail ?? code))
{
    internal bool PairingPending => method == "connect" && (code is "NOT_PAIRED" or "PAIRING_REQUIRED" ||
        detail is "PAIRING_REQUIRED" or "PAIRING_PENDING" or "DEVICE_PAIRING_REQUIRED");
    internal bool Authorization => method == "connect" && (PairingPending || code is "UNAUTHORIZED" or "FORBIDDEN" ||
        detail?.StartsWith("AUTH_", StringComparison.Ordinal) == true || detail?.Contains("PAIRING", StringComparison.Ordinal) == true ||
        detail?.Contains("DEVICE_IDENTITY", StringComparison.Ordinal) == true);
}

internal sealed class OpenClawSizeException() : LocalizedIOException(UiMessage.Resource("ClawDraftSize"));

internal sealed class OpenClawRpc : IDisposable
{
    const int ReceiveChunkBytes = 16 * 1024, MaxInboundBytes = 32 * 1024 * 1024;
    static readonly JsonSerializerOptions Wire = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    static readonly System.Net.Http.HttpMessageInvoker Transport = new(new System.Net.Http.SocketsHttpHandler {
        AllowAutoRedirect = false, UseCookies = false
    });
    readonly ClientWebSocket socket = new();
    readonly SemaphoreSlim writer = new(1);
    readonly CancellationTokenSource lifetime = new();
    readonly Dictionary<string, TaskCompletionSource<JsonElement>> pending = [];
    readonly TaskCompletionSource<JsonElement> challenge = new(TaskCreationOptions.RunContinuationsAsynchronously);
    long? lastSequence;
    bool disposed;
    public bool Closed { get; private set; }
    public event Action<string, JsonElement>? Event;
    public event Action? Ended;
    public int FrameLimit { get; set; } = MaxInboundBytes;

    internal async Task<JsonElement> ReadChallengeAsync(Uri endpoint, CancellationToken token)
    {
        await socket.ConnectAsync(endpoint, Transport, token);
        _ = PumpAsync();
        return await challenge.Task.WaitAsync(token);
    }

    internal static byte[] Serialize(string id, string method, object parameters) =>
        JsonSerializer.SerializeToUtf8Bytes(new { type = "req", id, method, @params = parameters }, Wire);
    internal static string NewId() => Guid.NewGuid().ToString("N");

    public async Task<JsonElement> CallAsync(string method, object parameters, CancellationToken token, Action? writing = null)
    {
        if (Closed) throw UiMessage.Resource("ClawEnded").AsException(text => new IOException(text));
        var id = NewId();
        var bytes = Serialize(id, method, parameters);
        if (bytes.Length > FrameLimit) throw new OpenClawSizeException();
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending.Add(id, completion);
        try
        {
            await writer.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                writing?.Invoke();
                await socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, token);
            }
            finally { writer.Release(); }
            var response = await completion.Task.WaitAsync(token);
            if (!response.Flag("ok"))
            {
                var error = response.Member("error");
                throw new OpenClawRefusal(method, SafeCode(error.Field("code")) ?? "request_rejected",
                    SafeCode(error.Member("details").Field("code")) ?? SafeCode(error.Member("details").Field("reason")));
            }
            return response.Member("payload");
        }
        finally { pending.Remove(id); }
    }

    static string? SafeCode(string? value)
    {
        const int MaxCodeChars = 96;
        return value is { Length: > 0 and <= MaxCodeChars } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') ? value : null;
    }
    async Task PumpAsync()
    {
        var buffer = new byte[ReceiveChunkBytes];
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                using var frame = new MemoryStream();
                ValueWebSocketReceiveResult part;
                do
                {
                    part = await socket.ReceiveAsync(buffer.AsMemory(), lifetime.Token);
                    if (part.MessageType != WebSocketMessageType.Text || frame.Length + part.Count > MaxInboundBytes)
                        throw UiMessage.Resource("ClawBadFrame").AsException(text => new IOException(text));
                    frame.Write(buffer, 0, part.Count);
                } while (!part.EndOfMessage);
                using var json = JsonDocument.Parse(frame.GetBuffer().AsMemory(0, (int)frame.Length));
                var data = json.RootElement;
                if (data.Field("type") == "res" && data.Field("id") is { } id && pending.TryGetValue(id, out var waiter))
                    waiter.TrySetResult(data.Clone());
                else if (data.Field("type") == "event" && data.Field("event") is { } name)
                {
                    if (data.Number("seq") is long seq)
                    {
                        if (seq <= lastSequence) continue;
                        if (lastSequence != null && seq != lastSequence + 1) throw UiMessage.Resource("ClawBadTraffic").AsException(text => new IOException(text));
                        lastSequence = seq;
                    }
                    var payload = data.Member("payload");
                    if (name == "connect.challenge") challenge.TrySetResult(payload.Clone());
                    else Event?.Invoke(name, payload);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or WebSocketException or OperationCanceledException or ObjectDisposedException or JsonException) { }
        finally
        {
            Closed = true;
            var error = UiMessage.Resource("ClawSocketEnded").AsException(text => new IOException(text));
            challenge.TrySetException(error);
            foreach (var call in pending.Values) call.TrySetException(error);
            Ended?.Invoke();
        }
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        lifetime.Cancel();
        socket.Dispose();
        lifetime.Dispose();
    }
}
