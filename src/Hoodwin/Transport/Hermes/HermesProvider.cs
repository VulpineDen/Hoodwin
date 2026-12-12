internal sealed class HermesProvider(HermesAccess access) : ITransportProvider
{
    public const string Id = "hermes";
    public static readonly ProviderScope Local = new(Id, "http://127.0.0.1:9120/");
    // Hermes' public effort scale; a route may clamp the requested level and reports its wire value.
    public static readonly string[] Efforts = ["none", "minimal", "low", "medium", "high", "xhigh", "max", "ultra"];
    public static bool ValidEffort(string value) => value == "reset" || Efforts.Contains(value);
    public HermesChannel Channel { get; } = new(access, picker: false);
    public IDestinationChannel Connection => Channel;
    public IDestinationChannel Gameplay => Channel;
    public IDestinationChannel OpenPicker() => new HermesChannel(access, picker: true);
    public bool RetainsConnectionForGameplay => true;
    public string DisplayName => "Hermes";
    public string HistoryName => DisplayName;
    public Task ForgetSignInAsync(Uri endpoint) => access.ForgetSignInAsync(endpoint);
    public ProviderScope DefaultScope => Local;
    public Task<IReadOnlyList<ProviderAgent>> ListAgentsAsync(IDestinationChannel picker, ProviderScope scope, CancellationToken token) =>
        ((HermesChannel)picker).AgentsAsync(scope, token);
    public string? ParseConversationId(string input) => string.IsNullOrWhiteSpace(input) ? null : input.Trim();
    public UiMessage DescribeProgress(ServiceProgress progress) => (progress.Kind, progress.Phase) switch
    {
        ("introduction", ServicePhase.WaitingForResponse) => UiMessage.Resource("WaitIntro"),
        ("introduction", _) => UiMessage.Resource("IntroduceProvider", DisplayName),
        (_, ServicePhase.WaitingForResponse) => UiMessage.Resource("WaitProviderAck", DisplayName),
        _ => UiMessage.Resource("SendProviderCheck", DisplayName)
    };

    public Task<string?> PrepareCreationAsync(ChatSelection selection, bool explicitCreation, string directory, CancellationToken token)
    {
        if (!explicitCreation) throw UiMessage.Resource("HermesRefreshCreate").AsException(text => new DestinationUnavailableException(text));
        return Task.FromResult(selection.ReasoningEffort);
    }
    public async Task<CreatedConversation> CreateConversationAsync(ServiceCoordinator services, ProviderScope scope, string? preparation,
        TimeSpan timeout, CancellationToken token, Action<ServiceProgress> progress)
    {
        try { return new(await Channel.CreateAsync(preparation, token)); }
        catch (DestinationUnavailableException) { throw; }
        catch (HermesRefusal ex) { throw UiMessage.WithDetail("HermesDeclined", ex).AsException(text => new DestinationUnavailableException(text)); }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or System.Net.WebSockets.WebSocketException)
        { throw UiMessage.Resource("HermesCheckCreated").AsException(text => new DestinationUnavailableException(text)); }
    }

    HermesTurn? active;
    CancellationTokenSource? ordinary;
    public Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, CancellationToken token,
        Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null) => RunAsync(request, checkpoint, null, progress, token);
    public async Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent> progress, CancellationToken token)
    {
        if (ordinary != null) throw UiMessage.Resource("HermesPending").AsException(text => new IOException(text));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        ordinary = cancellation;
        try { return await RunAsync(request, checkpoint, progress, null, cancellation.Token); }
        finally { ordinary = null; }
    }
    async Task<ServiceReceipt> RunAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent>? update,
        Action<ServiceProgress>? progress, CancellationToken token)
    {
        if (active != null || request.Scope != Channel.Scope || request.ConversationId == null || request.ConversationId != Channel.SessionId)
            throw UiMessage.Resource("NoHermesSession").AsException(text => new IOException(text));
        active = new(Channel, access, request, checkpoint, update, progress);
        Channel.Exchanging = true;
        try { return await active.RunAsync(token); }
        finally { active = null; Channel.Exchanging = false; }
    }
    public bool CancelOrdinary()
    {
        if (ordinary == null) return false;
        active?.RequestCancel();
        ordinary.Cancel();
        return true;
    }
    public Task DiscardUserDraftAsync(ServiceRequest request, CancellationToken token) => Task.CompletedTask;
}
