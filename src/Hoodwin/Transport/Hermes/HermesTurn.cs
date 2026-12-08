using System.Text;
using System.Text.Json;

internal sealed class HermesTurn(HermesChannel channel, HermesAccess access, ServiceRequest request, Action<ServiceRequest> checkpoint,
    Action<ResponseContent>? update, Action<ServiceProgress>? serviceProgress)
{
    const int MaxEarlyFrames = 256;
    const long MaxEarlyBytes = 2 * 1024 * 1024;
    static readonly TimeSpan CancelDeadline = TimeSpan.FromSeconds(3);
    readonly TaskCompletionSource<string> finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly List<JsonElement> early = [];
    readonly StringBuilder text = new();
    string publishedText = "";
    long earlyBytes;
    string? admission, replayEpoch;
    long? authorityEpoch, generation, lastSequence;
    bool sent, started, mixed, cancelRequested;
    string Sid => request.ConversationId!;
    public void RequestCancel() => cancelRequested = true;
    OrdinaryTurnException Failure() => new(admission != null ? OrdinaryTurnFailure.ReplyInterrupted :
        sent ? OrdinaryTurnFailure.ReplyUnconfirmed : OrdinaryTurnFailure.CancelledBeforeSend, "Hermes");

    public async Task<ServiceReceipt> RunAsync(CancellationToken token)
    {
        var rpc = channel.Rpc;
        rpc.Event += Observe;
        rpc.Ended += Lost;
        try
        {
            object[]? attachments = null;
            if (request.ImageBytes is { } bytes)
            {
                var staged = await rpc.CallAsync("image.attach_bytes", new { profile = request.Scope.AgentId, session_id = Sid,
                    filename = request.ImageMime == "image/jpeg" ? "hoodwin.jpg" : "hoodwin.png", content_base64 = Convert.ToBase64String(bytes) }, token);
                if (!staged.Flag("attached") || staged.Field("path") is not { Length: > 0 } path ||
                    staged.Field("mime") != request.ImageMime || staged.Number("bytes") != bytes.Length)
                    throw UiMessage.Resource("HermesUploadFailed").AsException(text => new IOException(text));
                attachments = [new { path, mime = request.ImageMime }];
            }
            token.ThrowIfCancellationRequested();
            checkpoint(request with { MayHaveSent = true });
            sent = true;
            serviceProgress?.Invoke(new(request.Kind, ServicePhase.Sending));
            var receipt = await rpc.CallAsync("prompt.submit", new { profile = request.Scope.AgentId, session_id = Sid,
                submission_id = request.Id, text = request.SubmittedText, attachments }, token);
            var target = receipt.Member("ref");
            if (target.Field("session_id") != Sid || target.Field("profile_id") != channel.ProfileHome ||
                receipt.Field("admission_id") is not { Length: > 0 } id || receipt.Number("authority_epoch") is not long epoch ||
                receipt.Field("status") is not ("queued" or "started" or "terminal")) throw Failure();
            authorityEpoch = epoch;
            generation = receipt.Number("execution_generation");
            admission = id;
            checkpoint(request with { MayHaveSent = true, MessageId = id });
            serviceProgress?.Invoke(new(request.Kind, ServicePhase.WaitingForResponse));
            foreach (var frame in early) Apply(frame);
            early.Clear();
            if (receipt.Field("status") == "terminal" && !finished.Task.IsCompleted) Lost();
            var answer = await finished.Task.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (request.Kind == "user" && update != null)
                await HermesResponseImages.PublishAsync(answer, access, new Uri(request.Scope.AccountOrEndpoint), update, token);
            if (request.Kind is "user" or "introduction") return new(Sid, id);
            var lines = answer.Trim().Replace("\r\n", "\n").Split('\n');
            const int HandshakeLines = 2;
            if (lines.Length != HandshakeLines || lines[0] != "HOODWIN_OK " + request.Id || AgentIdentity.Parse(lines[1]) is not { } agent)
                throw UiMessage.Resource("HermesAckMissing").AsException(text => new ServiceResponseException(text));
            return new(Sid, id, agent);
        }
        catch (OperationCanceledException) when (cancelRequested)
        {
            if (admission != null && !mixed && !finished.Task.IsCompleted && !rpc.Closed)
            {
                using var deadline = new CancellationTokenSource(CancelDeadline);
                try { await rpc.CallAsync("prompt.cancel", new { profile = request.Scope.AgentId, session_id = Sid, admission_id = admission }, deadline.Token); }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or System.Net.WebSockets.WebSocketException) { }
            }
            throw Failure();
        }
        catch (Exception ex) when (request.Kind == "user" && sent && ex is not OrdinaryTurnException &&
            ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException or System.Net.WebSockets.WebSocketException)
        { throw Failure(); }
        finally { rpc.Event -= Observe; rpc.Ended -= Lost; }
    }

    void Lost() => finished.TrySetException(Failure());
    void Ambiguous() { mixed = true; Lost(); }

    void Observe(JsonElement frame, int frameBytes)
    {
        if (!sent || finished.Task.IsCompleted || frame.Field("session_id") != Sid) return;
        if (admission != null) { Apply(frame); return; }
        // Replies and events travel independently. Publish nothing until the correlated ACK identifies the admission.
        if (early.Count >= MaxEarlyFrames || (earlyBytes += frameBytes) > MaxEarlyBytes) { Ambiguous(); return; }
        early.Add(frame.Clone());
    }

    void Apply(JsonElement frame)
    {
        if (finished.Task.IsCompleted) return;
        var type = frame.Field("type");
        var payload = frame.Member("payload");
        if (type == "session.replay_gap") { Ambiguous(); return; }
        var owned = frame.Field("admission_id") == admission;
        if (frame.Number("authority_epoch") is long epoch && epoch != authorityEpoch) { Ambiguous(); return; }
        if (frame.Field("replay_epoch") is { } replay && replayEpoch != null && replay != replayEpoch) { Ambiguous(); return; }
        if (frame.Number("seq") is long seq)
        {
            if (lastSequence >= seq) return;
            if (lastSequence != null && seq != lastSequence + 1) { Ambiguous(); return; }
            lastSequence = seq;
        }
        replayEpoch ??= frame.Field("replay_epoch");
        if (type == "session.info" && payload.Member("pending") is { ValueKind: JsonValueKind.Array } pending &&
            pending.EnumerateArray().Any(p => p.Field("status") == "unknown" ||
                p.Flag("steering") && (p.Field("admission_id") == admission || owned && p.Number("execution_generation") == generation))) { Ambiguous(); return; }
        if (!owned) return;
        if (type is "session.steer" or "session.redirect" or "message.corrected") { Ambiguous(); return; }
        if (type is "reasoning.delta" or "tool.start" or "tool.complete")
        {
            if (request.Kind != "user" || !started || cancelRequested || update == null ||
                frame.Number("seq") == null || string.IsNullOrEmpty(frame.Field("replay_epoch")) ||
                frame.Number("authority_epoch") != authorityEpoch || frame.Number("execution_generation") != generation) return;
            ActivitySignal? signal = null;
            if (type == "reasoning.delta" && !string.IsNullOrWhiteSpace(payload.Field("text")))
                signal = new(AgentActivity.Thinking);
            else if (payload.Field("tool_id") is { Length: > 0 } id)
            {
                var activity = payload.Field("name") switch {
                    "web_search" => AgentActivity.SearchingWeb,
                    "image_generate" => AgentActivity.GeneratingImage,
                    "write_file" or "patch" => AgentActivity.EditingFiles,
                    "terminal" => AgentActivity.RunningCommand,
                    _ => AgentActivity.Waiting
                };
                if (type == "tool.complete") signal = ActivitySignal.End(id);
                else if (type == "tool.start") signal = new(activity, activity == AgentActivity.Waiting ? null : id);
            }
            if (signal != null) update(new(publishedText, [], Markdown: true) { Activity = signal });
            return;
        }
        if (type is not ("message.start" or "message.delta" or "message.complete")) return;
        if (frame.Number("seq") == null || string.IsNullOrEmpty(frame.Field("replay_epoch")) ||
            frame.Number("authority_epoch") != authorityEpoch || frame.Number("execution_generation") is not long current ||
            generation != null && generation != current) { Ambiguous(); return; }
        generation = current;
        if (type == "message.start") { if (started) Ambiguous(); else started = true; return; }
        if (!started) { Ambiguous(); return; }
        if (type == "message.delta")
        {
            if (payload.Field("text") is { } delta)
            {
                text.Append(delta);
                publishedText = text.ToString();
                if (!cancelRequested) update?.Invoke(new(publishedText, [], Markdown: true));
            }
            else if (payload.Member("text").ValueKind == JsonValueKind.Null) text.Clear();
            return;
        }
        if (payload.Field("admission_id") != admission || payload.Field("status") != "complete" || payload.Field("outcome") != "completed" ||
            payload.Member("persisted_turn").Field("submission_id") is { } input && input != request.Id) { Ambiguous(); return; }
        var answer = payload.Field("text");
        if (string.IsNullOrEmpty(answer)) answer = payload.Field("content");
        if (string.IsNullOrEmpty(answer)) answer = text.ToString();
        if (string.IsNullOrWhiteSpace(answer) && request.Kind != "introduction") Lost();
        else finished.TrySetResult(answer);
    }
}
