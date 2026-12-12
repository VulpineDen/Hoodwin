using System.Net.WebSockets;
using System.Text.Json;

// Only the live events and ACK for this submission can advance its observation.
internal sealed class OpenClawTurn(OpenClawChannel channel, ServiceRequest request, Action<ServiceRequest> checkpoint,
    Action<ResponseContent>? update, Action<ServiceProgress>? serviceProgress, CancellationToken owner) : IDisposable
{
    const int EarlyFrameLimit = 256, EarlyByteLimit = 2 * 1024 * 1024;
    static readonly TimeSpan AbortTimeout = TimeSpan.FromSeconds(3);
    readonly CancellationTokenSource observation = CancellationTokenSource.CreateLinkedTokenSource(owner);
    readonly TaskCompletionSource<string> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // Keep only reply text and routing fields while post-send session verification is pending.
    sealed record Reply(string? State, string? Snapshot, string? Delta, bool Replace, ActivitySignal? Activity = null);
    readonly List<Reply> early = [];
    readonly HashSet<string> otherInputs = [];
    int earlyBytes;
    bool writing, accepted, checkedSession, cancelled, ambiguous;
    string? execution;
    string answer = "";
    enum TextState { Streaming, Committed, ResetAfterCommit }
    TextState textState;
    OpenClawResponseImages.Reference[] images = [];
    string? mediaMessageId;
    bool sawFinal, hasStructuredImages;
    string Key => request.ConversationId!;
    string Agent => request.Scope.AgentId!;
    OrdinaryTurnException Failure() => new(accepted ? OrdinaryTurnFailure.ReplyInterrupted :
        writing ? OrdinaryTurnFailure.ReplyUnconfirmed : OrdinaryTurnFailure.CancelledBeforeSend, "OpenClaw");
    bool CanAbort => checkedSession && !ambiguous && !channel.SessionChanged && !done.Task.IsCompleted && execution != null;
    internal bool CancelUser()
    {
        if (request.Kind != "user") return false;
        cancelled = true;
        observation.Cancel();
        return true;
    }
    public async Task<ServiceReceipt> RunAsync()
    {
        var token = observation.Token;
        var rpc = channel.Rpc;
        var sessionId = channel.ExpectedSessionId!;
        var receipt = request with { OpenClawSessionId = sessionId };
        rpc.Event += Observe;
        rpc.Ended += Lost;
        try
        {
            await channel.DescribeAsync(Key, token);
            if (request.ImageBytes is { } bytes && bytes.Length > channel.MaxImageBytes)
                throw new OpenClawSizeException();
            var parameters = OpenClawPayload.Parameters(Key, Agent, sessionId, request.Id, request.SubmittedText, request.ImageBytes, request.ImageMime);
            serviceProgress?.Invoke(new(request.Kind, ServicePhase.Sending));
            var ack = await rpc.CallAsync("chat.send", parameters, token, () =>
            {
                checkpoint(receipt with { MayHaveSent = true });
                writing = true;
            });
            if (ack.Field("runId") != request.Id || ack.Field("status") != "started") throw Failure();
            accepted = true;
            checkpoint(receipt with { MayHaveSent = true, MessageId = request.Id });
            // The triggering send itself may rotate an idle or daily-reset session.
            await channel.DescribeAsync(Key, token);
            checkedSession = true;
            serviceProgress?.Invoke(new(request.Kind, ServicePhase.WaitingForResponse));
            foreach (var reply in early) Apply(reply);
            early.Clear();
            var result = await done.Task.WaitAsync(token);
            await channel.DescribeAsync(Key, token);
            if (request.Kind == "user" && update != null)
                await OpenClawResponseImages.PublishAsync(result, images, channel, mediaMessageId, content => {
                    if (channel.SessionChanged) throw Failure();
                    update(content);
                }, token);
            if (request.Kind is "user" or "introduction") return new(Key, request.Id);
            if (AgentIdentity.ParseAcknowledgement(result, request.Id) is not { } name)
                throw UiMessage.Resource("ClawAckMissing").AsException(text => new ServiceResponseException(text));
            return new(Key, request.Id, name);
        }
        catch (OpenClawSizeException) when (request.Kind == "user")
        { throw new OrdinaryTurnException(OrdinaryTurnFailure.DraftTooLarge, "OpenClaw"); }
        catch (OperationCanceledException) when (cancelled)
        {
            if (CanAbort && !rpc.Closed)
            {
                using var timeout = new CancellationTokenSource(AbortTimeout);
                try
                {
                    await channel.DescribeAsync(Key, timeout.Token);
                    // An intervening input or terminal frame can arrive during the metadata read or socket write wait.
                    if (CanAbort)
                        await rpc.CallAsync("chat.abort", new { sessionKey = Key, agentId = Agent, sessionId, runId = execution }, timeout.Token,
                            () => { if (!CanAbort) throw new OperationCanceledException(); });
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or WebSocketException) { }
            }
            throw Failure();
        }
        catch (Exception ex) when (request.Kind == "user" && ex is IOException or WebSocketException && ex is not OrdinaryTurnException)
        { throw Failure(); }
        finally { rpc.Event -= Observe; rpc.Ended -= Lost; }
    }

    void Lost() => done.TrySetException(Failure());
    void Reject() { ambiguous = true; Lost(); }
    void Observe(string name, JsonElement p)
    {
        if (!writing || done.Task.IsCompleted || p.Field("sessionKey") != Key ||
            name is not ("chat" or "session.message" or "socket.drain" or "sessions.changed" or "agent" or "session.tool")) return;
        if (p.Field("agentId") is { } agent ? agent != Agent : !Key.StartsWith("agent:" + Agent + ":", StringComparison.Ordinal)) return;
        if (name == "socket.drain" || p.Member("session").Field("sessionId") is { } sid && sid != channel.ExpectedSessionId)
        { Reject(); return; }
        if (name == "sessions.changed" && p.Field("reason") == "agent.input.steering") { Reject(); return; }
        if (name == "sessions.changed") return;
        var msg = p.Member("message");
        var meta = msg.Member("__openclaw");
        var run = p.Field("runId");
        var storedRun = meta.Field("runId");
        if (name == "session.message" && msg.Field("role") == "user")
        {
            var input = meta.Field("idempotencyKey") ?? msg.Field("idempotencyKey");
            if (input == request.Id + ":user")
            {
                var actual = storedRun ?? run;
                if (actual != null && (run != null && run != actual && run != request.Id || !Bind(actual))) Reject();
            }
            else if ((storedRun ?? run) is { } other)
            {
                if (other == execution || other == request.Id || otherInputs.Count >= EarlyFrameLimit) Reject();
                else otherInputs.Add(other);
            }
            return;
        }

        // The Gateway can project queued chat events under the submitting client's original ID.
        // Only an owned user receipt establishes a physical execution ID for cancellation.
        if (run != null && run != request.Id && run != execution) return;
        if (run == null && (execution == null || storedRun != execution)) return;
        if (storedRun != null && storedRun != (execution ?? request.Id)) { Reject(); return; }
        if (name is "agent" or "session.tool")
        {
            if (request.Kind != "user" || cancelled || sawFinal ||
                p.Field("sessionId") is { } sessionId && sessionId != channel.ExpectedSessionId) return;
            if (ReadActivity(p) is { } activity) Deliver(new(null, null, null, false, activity));
            return;
        }
        if (name == "session.message" && msg.Field("role") != "assistant") return;
        var reply = new Reply(name == "chat" ? p.Field("state") : "transcript", Text(msg), p.Field("deltaText"), p.Flag("replace"));
        if (!sawFinal && request.Kind == "user" && msg.Field("role") == "assistant" && reply.State is "transcript" or "final")
        {
            var blocks = OpenClawResponseImages.References(msg, reply.Snapshot);
            if (blocks.Length > 0) hasStructuredImages = true;
            else if (!hasStructuredImages && reply.Snapshot?.Contains("MEDIA:", StringComparison.Ordinal) == true)
            {
                // A later final can carry just the cleaned caption, after the transcript supplied the directive.
                var paths = new List<string>();
                var offsets = new List<int>();
                GatewayImageDirectives.Extract(reply.Snapshot, paths, offsets);
                blocks = paths.Select((path, index) => new OpenClawResponseImages.Reference(path, TextOffset: offsets[index])).ToArray();
            }
            if (blocks.Length > 0)
            {
                var messageId = p.Field("messageId") ?? meta.Field("id");
                mediaMessageId = messageId ?? (images.Select(i => i.Identity).SequenceEqual(blocks.Select(i => i.Identity)) ? mediaMessageId : null);
                images = blocks;
            }
        }
        if (reply.State == "final") sawFinal = true;
        Deliver(reply);
    }

    static ActivitySignal? ReadActivity(JsonElement frame)
    {
        var data = frame.Member("data");
        if (frame.Field("stream") == "thinking")
            return data.Field("phase") != "persisted" && !string.IsNullOrWhiteSpace(data.Field("delta"))
                ? new(AgentActivity.Thinking) : null;
        if (frame.Field("stream") != "tool" || data.Field("toolCallId") is not { Length: > 0 } id) return null;
        if (data.Field("phase") == "result") return ActivitySignal.End(id);
        if (data.Field("phase") is not ("start" or "update") || data.Field("name") is not { } name) return null;
        var activity = name switch {
            "web_search" => AgentActivity.SearchingWeb,
            "image_generate" => AgentActivity.GeneratingImage,
            "edit" or "write" or "apply_patch" => AgentActivity.EditingFiles,
            "exec" => AgentActivity.RunningCommand,
            _ => AgentActivity.Waiting
        };
        return new(activity, activity == AgentActivity.Waiting ? null : id);
    }

    void Deliver(Reply reply)
    {
        if (checkedSession) { Apply(reply); return; }
        if (early.Count >= EarlyFrameLimit || (earlyBytes += System.Text.Encoding.UTF8.GetByteCount(reply.Snapshot ?? "") +
            System.Text.Encoding.UTF8.GetByteCount(reply.Delta ?? "") +
            System.Text.Encoding.UTF8.GetByteCount(reply.Activity?.ItemId ?? "")) > EarlyByteLimit) { Reject(); return; }
        early.Add(reply);
    }

    void Apply(Reply reply)
    {
        if (done.Task.IsCompleted) return;
        if (reply.Activity is { } activity)
        {
            if (!cancelled) update?.Invoke(new(answer, [], Markdown: true) { Activity = activity });
            return;
        }
        switch (reply.State)
        {
            case "transcript":
                if (reply.Snapshot is { Length: > 0 } committed)
                {
                    textState = TextState.Committed;
                    Publish(committed);
                }
                break;
            case "delta":
                ApplyDelta(reply);
                break;
            case "final":
                if (reply.Snapshot is { Length: > 0 } final) Publish(final);
                if (answer.Length != 0 || images.Length != 0 || request.Kind == "introduction") done.TrySetResult(answer);
                else Lost();
                break;
            case "error":
            case "aborted":
                Lost();
                break;
        }
    }

    void ApplyDelta(Reply reply)
    {
        if (reply.Replace && textState != TextState.Streaming &&
            string.IsNullOrEmpty(reply.Snapshot) && string.IsNullOrEmpty(reply.Delta))
        {
            // The Gateway clears its stream after persisting the assistant message. Keep the
            // committed reply visible while any subsequent delta starts a fresh stream.
            textState = TextState.ResetAfterCommit;
            return;
        }

        bool reset = textState == TextState.ResetAfterCommit;
        var next = reply.Snapshot;
        if (next == null && reply.Delta is { } delta)
            next = reply.Replace || reset ? delta : answer + delta;
        if (next == null || reset && next.Length == 0) return;
        if (reset || next != answer) textState = TextState.Streaming;
        Publish(next);
    }

    bool Bind(string actual)
    {
        if (otherInputs.Contains(actual) || execution != null && execution != actual) return false;
        execution = actual;
        return true;
    }
    internal static string? Text(JsonElement msg)
    {
        if (msg.Field("role") != "assistant") return null;
        return msg.Field("content") ?? msg.Field("text") ?? (msg.Member("content").ValueKind == JsonValueKind.Array ?
            string.Join("\n", OpenClawChannel.Items(msg.Member("content")).Where(x => x.Field("type") is "text" or "output_text").Select(x => x.Field("text"))) : null);
    }
    void Publish(string value)
    {
        if (answer == value) return;
        answer = value;
        if (!cancelled) update?.Invoke(new(value, [], Markdown: true));
    }
    public void Dispose() => observation.Dispose();
}
