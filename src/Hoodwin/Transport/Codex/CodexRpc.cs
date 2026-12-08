using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;

internal sealed class CodexRpcException(string method, string description) : LocalizedIOException(
    description.Contains("active writer", StringComparison.OrdinalIgnoreCase)
        ? UiMessage.Resource("CodexInUse")
        : UiMessage.Resource("CodexDeniedMethod", method))
{
    public bool WriterConflict { get; } = description.Contains("active writer", StringComparison.OrdinalIgnoreCase);
}

internal static class CodexJson
{
    public static string? Field(this JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) &&
        field.ValueKind == JsonValueKind.String ? field.GetString() : null;
}

// The pump and observers run on the controller's dispatcher, in wire order.
internal sealed class CodexRpc : IDisposable
{
    static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(3);
    readonly Process process;
    readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> pending = new();
    readonly SemaphoreSlim writing = new(1);
    readonly Task pump;
    long nextId;
    public bool Closed { get; private set; }
    public event Action<string, JsonElement>? Notification;
    public event Action? Ended;

    public CodexRpc(string executable)
    {
        var info = CodexCli.Command(executable, "app-server", "--stdio");
        info.RedirectStandardInput = true;
        info.StandardInputEncoding = new UTF8Encoding(false);
        try { process = Process.Start(info) ?? throw UiMessage.Resource("CodexStartError").AsException(text => new IOException(text)); }
        catch (System.ComponentModel.Win32Exception ex) { throw UiMessage.Resource("CheckCli").AsException(text => new IOException(text, ex)); }
        // Drain diagnostics independently. They can contain paths or conversation content.
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        pump = PumpAsync();
    }

    public async Task InitializeAsync(CancellationToken token)
    {
        var version = typeof(CodexRpc).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        await CallAsync("initialize", new { clientInfo = new { name = "hoodwin", title = "Hoodwin", version },
            capabilities = new { experimentalApi = true } }, token);
        await WriteAsync(new { method = "initialized" }, token);
    }

    public async Task<JsonElement> CallAsync(string method, object parameters, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Closed) throw UiMessage.Resource("CodexClosed").AsException(text => new EndOfStreamException(text));
        var id = Interlocked.Increment(ref nextId);
        var reply = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = reply;
        try
        {
            await WriteAsync(new { id, method, @params = parameters }, token);
            var message = await reply.Task.WaitAsync(token);
            if (message.TryGetProperty("error", out var error))
                throw new CodexRpcException(method, error.Field("message") ?? "");
            return message.GetProperty("result");
        }
        finally { pending.TryRemove(id, out _); }
    }

    async Task WriteAsync(object message, CancellationToken token)
    {
        await writing.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(), token);
            await process.StandardInput.FlushAsync(token);
        }
        finally { writing.Release(); }
    }

    async Task PumpAsync()
    {
        try
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (line.Length == 0) continue;
                using var doc = JsonDocument.Parse(line);
                var message = doc.RootElement;
                var method = message.Field("method");
                if (message.TryGetProperty("id", out var id))
                {
                    if (method != null)
                    {
                        // Hoodwin has no UI for granting tool permissions or interactive input.
                        const int UnsupportedMethod = -32601;
                        await WriteAsync(new { id, error = new { code = UnsupportedMethod, message = "Unsupported client request" } }, CancellationToken.None);
                    }
                    else if (id.TryGetInt64(out var key) && pending.TryGetValue(key, out var reply))
                        reply.TrySetResult(message.Clone());
                }
                else if (method != null && message.TryGetProperty("params", out var parameters))
                    Notification?.Invoke(method, parameters);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or KeyNotFoundException) { }
        finally
        {
            Closed = true;
            foreach (var reply in pending.Values) reply.TrySetException(new EndOfStreamException("The Codex connection closed."));
            Ended?.Invoke();
        }
    }

    public async Task CloseAsync()
    {
        try
        {
            if (!process.HasExited) process.StandardInput.Close();
            await Task.WhenAll(process.WaitForExitAsync(), pump).WaitAsync(ShutdownTimeout);
        }
        catch (TimeoutException) { }
        catch (IOException) when (Closed || process.HasExited) { }
        finally { Dispose(); }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        finally { process.Dispose(); }
    }
    bool disposed;
}
