internal sealed class OpenClawProvider(OpenClawAccess access) : ITransportProvider
{
    internal const string Id = "openclaw";
    internal static readonly ProviderScope Local = new(Id, "ws://127.0.0.1:18789/");
    public string DisplayName => "OpenClaw";
    public string HistoryName => DisplayName;
    public ProviderScope DefaultScope => Local;
    internal OpenClawChannel Channel { get; } = new(access, picker: false);
    public IDestinationChannel Connection => Channel;
    public IDestinationChannel Gameplay => Channel;
    public bool RetainsConnectionForGameplay => true;
    public IDestinationChannel OpenPicker() => new OpenClawChannel(access, picker: true);
    public Task<IReadOnlyList<ProviderAgent>> ListAgentsAsync(IDestinationChannel picker, ProviderScope scope, CancellationToken token) =>
        ((OpenClawChannel)picker).AgentsAsync(scope, token);
    public string? ParseConversationId(string input) => string.IsNullOrWhiteSpace(input) ? null : input;
    public string DescribeProgress(ServiceProgress progress) => progress.Kind == "introduction" ?
        "Introducing GameFox in the new OpenClaw chat…" : "Checking the OpenClaw agent and conversation…";
    public Task<string?> PrepareCreationAsync(ChatSelection selection, bool explicitCreation, string directory, CancellationToken token)
    {
        if (!explicitCreation) throw new DestinationUnavailableException("OpenClaw creation is unconfirmed. Refresh the list before selecting or creating a chat.");
        return Task.FromResult(selection.ReasoningEffort);
    }
    public async Task<CreatedConversation> CreateConversationAsync(ServiceCoordinator services, ProviderScope scope, string? preparation,
        TimeSpan timeout, CancellationToken token, Action<ServiceProgress> progress)
    {
        try { return await Channel.CreateAsync(preparation, token); }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or System.Net.WebSockets.WebSocketException)
        { throw new DestinationUnavailableException("OpenClaw creation was not confirmed. Refresh the session list. " + ex.Message); }
    }
    OpenClawTurn? active;
    public bool CancelOrdinary() => active?.CancelUser() == true;
    public Task DiscardUserDraftAsync(ServiceRequest request, CancellationToken token) => Task.CompletedTask;
    public Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, CancellationToken token,
        Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null) => RunAsync(request, checkpoint, null, progress, token);
    public Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent> progress, CancellationToken token) =>
        RunAsync(request, checkpoint, progress, null, token);

    async Task<ServiceReceipt> RunAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent>? update,
        Action<ServiceProgress>? progress, CancellationToken token)
    {
        if (active != null || request.ConversationId == null || request.ConversationId != Channel.SessionKey || request.Scope != Channel.Scope)
            throw new IOException("The selected OpenClaw conversation is unavailable.");
        using var turn = new OpenClawTurn(Channel, request, checkpoint, update, progress, token);
        active = turn;
        Channel.Exchanging = true;
        try { return await turn.RunAsync(); }
        finally { active = null; Channel.Exchanging = false; }
    }
}

internal static class OpenClawPayload
{
    // Wire IDs produced for an ordinary submission and its independent RPC envelope are fixed-width.
    static readonly string SampleId = Guid.Empty.ToString("N");
    const int Base64GroupBytes = 3, Base64GroupCharacters = 4;
    internal static object Parameters(string key, string agentId, string sessionId, string id, string text, byte[]? image, string? mime) =>
        new { sessionKey = key, agentId, sessionId, idempotencyKey = id, message = text, queueMode = "followup", deliver = false,
            attachments = image == null ? null : new[] { new { type = "image", mimeType = mime,
                fileName = mime == "image/jpeg" ? "gamefox.jpg" : "gamefox.png", content = image } } };
    internal static int ImageBudget(OpenClawChannel channel, string text)
    {
        if (channel.SessionKey == null || channel.ExpectedSessionId == null) return 0;
        var envelope = Parameters(channel.SessionKey, channel.Scope!.AgentId!, channel.ExpectedSessionId, SampleId, text, [], "image/jpeg");
        int room = channel.Rpc.FrameLimit - OpenClawRpc.Serialize(SampleId, "chat.send", envelope).Length;
        return Math.Min(ImageSelection.MaxBytes, Math.Min(channel.MaxImageBytes, Math.Max(0, room / Base64GroupCharacters * Base64GroupBytes)));
    }
    internal static bool Fits(OpenClawChannel channel, string text, ImageSelection? image)
    {
        if (channel.SessionKey == null || channel.ExpectedSessionId == null) return false;
        if (image != null && image.Bytes.Length > channel.MaxImageBytes) return false;
        var data = Parameters(channel.SessionKey, channel.Scope!.AgentId!, channel.ExpectedSessionId, SampleId, text, image?.Bytes, image?.Mime);
        return OpenClawRpc.Serialize(SampleId, "chat.send", data).Length <= channel.Rpc.FrameLimit;
    }
}
