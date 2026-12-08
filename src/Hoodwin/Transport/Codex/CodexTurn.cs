using System.Text;
using System.Text.Json;

internal sealed class CodexTurn(CodexRpc rpc, ServiceRequest request, Action<ServiceRequest> checkpoint,
    Action<ResponseContent>? update, Action<ServiceProgress>? serviceProgress)
{
    static readonly TimeSpan InterruptTimeout = TimeSpan.FromSeconds(2);
    readonly TaskCompletionSource<string> finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly List<(string Method, JsonElement Data)> early = [];
    readonly Dictionary<string, string?> phases = new(StringComparer.Ordinal);
    string? turnId, inputId, finalId;
    readonly StringBuilder finalText = new();
    readonly CodexResponseImages images = new();
    bool sawStart, finalClosed, interruptRequested;
    string ThreadId => request.ConversationId ?? throw UiMessage.Resource("NoCodexThread").AsException(text => new InvalidOperationException(text));
    OrdinaryTurnException Interrupted() => new(inputId == null ? OrdinaryTurnFailure.ReplyUnconfirmed : OrdinaryTurnFailure.ReplyInterrupted, "Codex");

    public void RequestInterrupt() => interruptRequested = CanInterrupt;
    bool CanInterrupt => !finished.Task.IsCompleted && sawStart && inputId != null && turnId != null && !rpc.Closed;

    public async Task<ServiceReceipt> RunAsync(string? imagePath, CodexModelChoice? choice, CancellationToken token)
    {
        var input = new List<object> { new { type = "text", text = request.SubmittedText, text_elements = Array.Empty<object>() } };
        if (imagePath != null) input.Add(new { type = "localImage", path = imagePath });
        rpc.Notification += Observe;
        rpc.Ended += Lost;
        try
        {
            token.ThrowIfCancellationRequested();
            checkpoint(request with { MayHaveSent = true });
            serviceProgress?.Invoke(new(request.Kind, ServicePhase.Sending));
            var response = await rpc.CallAsync("turn/start", new { threadId = ThreadId, clientUserMessageId = request.Id,
                input, model = choice?.Model, effort = choice?.Effort }, token);
            turnId = response.GetProperty("turn").Field("id") ?? throw Interrupted();
            foreach (var (method, data) in early) Apply(method, data);
            early.Clear();
            var answer = await finished.Task.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (update != null)
            {
                update(new(answer, images.Snapshot(), GenerationComplete: true, Markdown: true));
            }
            if (request.Kind is not ("user" or "introduction"))
            {
                var lines = answer.Trim().Replace("\r\n", "\n").Split('\n');
                const int HandshakeLines = 2;
                if (lines.Length != HandshakeLines || lines[0] != "HOODWIN_OK " + request.Id || AgentIdentity.Parse(lines[1]) is not { } agent)
                    throw UiMessage.Resource("CodexAckMissing").AsException(text => new ServiceResponseException(text));
                return new(ThreadId, inputId!, agent);
            }
            return new(ThreadId, inputId!);
        }
        catch (OperationCanceledException) when (interruptRequested && CanInterrupt)
        {
            using var deadline = new CancellationTokenSource(InterruptTimeout);
            try { await rpc.CallAsync("turn/interrupt", new { threadId = ThreadId, turnId }, deadline.Token); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
            throw;
        }
        catch (Exception ex) when (request.Kind == "user" && ex is not OrdinaryTurnException &&
            ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw Interrupted();
        }
        finally
        {
            rpc.Notification -= Observe;
            rpc.Ended -= Lost;
            if (images.Finish()) update?.Invoke(new(finalText.ToString(), images.Snapshot(), Markdown: true));
        }
    }

    void Lost() => finished.TrySetException(Interrupted());

    void Observe(string method, JsonElement data)
    {
        if (data.Field("threadId") != ThreadId || finished.Task.IsCompleted ||
            method is not ("turn/started" or "turn/completed" or "item/started" or "item/completed" or "item/agentMessage/delta")) return;
        if (turnId == null)
        {
            // Notifications may precede the JSON-RPC result that identifies our candidate turn.
            const int MaxEarlyEvents = 512;
            if (early.Count >= MaxEarlyEvents) { Lost(); return; }
            early.Add((method, data.Clone()));
        }
        else Apply(method, data);
    }

    void Apply(string method, JsonElement data)
    {
        if (finished.Task.IsCompleted) return;
        if (method is "turn/started" or "turn/completed")
        {
            var turn = data.GetProperty("turn");
            if (turn.Field("id") != turnId) return;
            if (method == "turn/started") { sawStart = true; return; }
            if (turn.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                    if (item.Field("type") == "userMessage") CheckInput(item);
                if (!finished.Task.IsCompleted && sawStart && inputId != null && update != null)
                {
                    int offset = 0;
                    foreach (var item in items.EnumerateArray())
                    {
                        if (finalId != null && item.Field("id") == finalId) offset = finalText.Length;
                        images.Observe(item, completed: true, offset);
                    }
                }
            }
            var hasAnswer = finalClosed && !string.IsNullOrWhiteSpace(finalText.ToString()) ||
                request.Kind == "user" && images.HasImages && (finalId == null || finalClosed);
            if (!sawStart || inputId == null || turn.Field("status") != "completed" || request.Kind != "introduction" && !hasAnswer)
                Lost();
            else
            {
                images.Finish();
                finished.TrySetResult(finalText.ToString());
            }
            return;
        }
        if (data.Field("turnId") != turnId) return;
        if (method == "item/agentMessage/delta")
        {
            if (inputId != null && finalId != null && data.Field("itemId") == finalId && !finalClosed)
            {
                finalText.Append(data.Field("delta"));
                update?.Invoke(new(finalText.ToString(), images.Snapshot(), Markdown: true));
            }
            return;
        }
        var entry = data.GetProperty("item");
        if (entry.Field("type") == "userMessage") { CheckInput(entry); return; }
        if (entry.Field("type") == "agentMessage")
        {
            if (entry.Field("delivery") == "async") return;
            if (!sawStart || inputId == null || entry.Field("id") is not { Length: > 0 } id) { Lost(); return; }
            var phase = entry.Field("phase") ?? phases.GetValueOrDefault(id);
            phases[id] = phase;
            if (phase != "final_answer") return;
            if (finalId != null && finalId != id) { Lost(); return; }
            finalId = id;
            if (request.Kind == "user" && !interruptRequested)
                update?.Invoke(new(finalText.ToString(), images.Snapshot(), Markdown: true) {
                    Activity = method == "item/started" ? new(AgentActivity.Writing, id) : ActivitySignal.End(id)
                });
            if (method == "item/completed")
            {
                finalClosed = true;
                finalText.Clear().Append(entry.Field("text"));
            }
            return;
        }
        if (sawStart && inputId != null && update != null)
        {
            bool ended = method == "item/completed";
            var changedImages = images.Observe(entry, ended, finalText.Length);
            ActivitySignal? signal = null;
            if (request.Kind == "user" && !interruptRequested && entry.Field("id") is { Length: > 0 } itemId)
            {
                var activity = entry.Field("type") switch {
                    "reasoning" => AgentActivity.Thinking,
                    "webSearch" when entry.Member("action").Field("type") == "search" => AgentActivity.SearchingWeb,
                    "fileChange" => AgentActivity.EditingFiles,
                    "commandExecution" => AgentActivity.RunningCommand,
                    "imageGeneration" => AgentActivity.GeneratingImage,
                    _ => AgentActivity.Waiting
                };
                if (ended) signal = ActivitySignal.End(itemId);
                else if (activity != AgentActivity.Waiting) signal = new(activity, itemId);
            }
            if (changedImages || signal != null)
                update(new(finalText.ToString(), images.Snapshot(), Markdown: true) { Activity = signal });
        }
    }

    void CheckInput(JsonElement item)
    {
        if (finished.Task.IsCompleted) return;
        var id = item.Field("id");
        if (!sawStart || id == null || item.Field("clientId") != request.Id || inputId != null && id != inputId)
        {
            Lost();
            return;
        }
        if (inputId != null) return;
        inputId = id;
        checkpoint(request with { MayHaveSent = true, MessageId = id });
        serviceProgress?.Invoke(new(request.Kind, ServicePhase.WaitingForResponse));
    }
}
