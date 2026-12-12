internal sealed record ChatChoice(string Id, string Title, string? WorkingDirectory = null, string? Model = null, string? ReasoningEffort = null)
{
    public string? BackingSessionId { get; init; }
    public OpenClawReasoning? OpenClawReasoning { get; init; }
    public string? PickerLabel { get; init; }
    public string LauncherTitle => PickerLabel ?? Title;
    public string DisplayTitle => PickerLabel ?? (WorkingDirectory == null ? Title : $"{Title}   ·   {WorkingDirectory}");
    public override string ToString() => DisplayTitle;
}

// Scope is stable even when a conversation title or the assistant's display name changes.
internal sealed record ProviderScope(string ProviderId, string AccountOrEndpoint, string? AgentId = null)
{
    public bool AcceptsConversationId(string? id)
    {
        if (string.IsNullOrWhiteSpace(ProviderId) || string.IsNullOrWhiteSpace(AccountOrEndpoint) ||
            AgentId != null && string.IsNullOrWhiteSpace(AgentId) || id != null && string.IsNullOrWhiteSpace(id)) return false;
        if (ProviderId == CodexProvider.Id) return AgentId == CodexProvider.Local.AgentId && (id == null || Guid.TryParseExact(id, "D", out _));
        if (ProviderId == OpenClawProvider.Id) return OpenClawAccess.Endpoint(AccountOrEndpoint)?.AbsoluteUri == AccountOrEndpoint && AgentId != null;
        if (ProviderId == HermesProvider.Id) return HermesAccess.Endpoint(AccountOrEndpoint)?.AbsoluteUri == AccountOrEndpoint && AgentId != null;
        if (ProviderId != ChatGptProvider.SignedInAccount.ProviderId) return true;
        return this == ChatGptProvider.SignedInAccount && (id == null || ChatGptProvider.ParseId(id) == id);
    }
}
internal sealed record CreatedConversation(string ConversationId, string? CreationMessageId = null, bool RequiresPersistenceCheck = false)
{
    public string? BackingSessionId { get; init; }
}
internal sealed record ProviderAgent(string Id, string Title)
{
    public OpenClawReasoning? OpenClawReasoning { get; init; }
}
internal sealed record DestinationView(string State, ChatChoice[] Chats, string? ConversationId, bool AtHome, string? Title,
    string? ErrorMessage = null, bool WaitingForThread = false)
{
    public bool Matches(string? id) => id == null ? AtHome : id == ConversationId;
}

internal enum PickerSignInState { Observe, Cancelled, Recheck }
internal sealed record PickerSignInResult(PickerSignInState State, UiMessage? Notice = null);

internal interface IDestinationChannel : IDisposable
{
    event Action? Failed;
    bool NeedsRecovery { get; }
    Task InitializeAsync(CancellationToken token);
    Task<DestinationView?> OpenAsync(ProviderScope scope, string? id, CancellationToken token, Action<UiMessage>? status = null);
    Task<DestinationView> ReadAsync(CancellationToken token);
    Task ReleaseAsync(CancellationToken token);
    bool ShowSignIn();
    Task<PickerSignInResult> SignInToPickerAsync(CancellationToken token);
    bool CanSignInAfterFailedRead => false;
    bool HasPickerAuthorization => false;
    bool SignInVisible => true;
    void HideSignIn();
}

internal interface ITransportProvider : IServiceBrowser, IUserBrowser
{
    string DisplayName { get; }
    string HistoryName { get; }
    bool RetainsConnectionForGameplay => false;
    bool CancelOrdinary() => false;
    ProviderScope DefaultScope { get; }
    IDestinationChannel Connection { get; }
    IDestinationChannel Gameplay { get; }
    IDestinationChannel OpenPicker();
    Task<IReadOnlyList<ProviderAgent>> ListAgentsAsync(IDestinationChannel picker, ProviderScope scope, CancellationToken token);
    UiMessage DescribeProgress(ServiceProgress progress);
    string? ParseConversationId(string input);
    Task<string?> PrepareCreationAsync(ChatSelection selection, bool explicitCreation, string dataDirectory, CancellationToken token);
    Task<CreatedConversation> CreateConversationAsync(ServiceCoordinator services, ProviderScope scope, string? preparation,
        TimeSpan timeout, CancellationToken token, Action<ServiceProgress> progress);
}

internal sealed class ProviderCatalog(params ITransportProvider[] providers) : IServiceBrowser, IUserBrowser
{
    public IReadOnlyList<ITransportProvider> Providers { get; } = Array.AsReadOnly(providers);
    public ITransportProvider Resolve(ProviderScope scope) =>
        Providers.FirstOrDefault(provider => provider.DefaultScope.ProviderId == scope.ProviderId)
        ?? throw UiMessage.Resource("SavedProviderGone").AsException(text => new InvalidDataException(text));

    public Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, CancellationToken token,
        Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null) =>
        Resolve(request.Scope).ExchangeAsync(request, checkpoint, token, progress, deadline);

    public Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint,
        Action<ResponseContent> progress, CancellationToken token) =>
        Resolve(request.Scope).SendUserAsync(request, checkpoint, progress, token);

    public Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent> progress,
        CancellationToken token, Func<CancellationToken, Task> finishImages) =>
        Resolve(request.Scope).SendUserAsync(request, checkpoint, progress, token, finishImages);

    public Task DiscardUserDraftAsync(ServiceRequest request, CancellationToken token) =>
        Resolve(request.Scope).DiscardUserDraftAsync(request, token);
}
