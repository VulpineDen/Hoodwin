internal sealed record PageSnapshot(string State, ChatChoice[] Chats, string Path, bool Draft = false,
    RestoredServiceDraft? ServiceDraft = null, string? PageTitle = null, string? ErrorMessage = null, bool WaitingForThread = false,
    bool SignInFormVisible = false);
internal interface ISetupBrowser : IDisposable
{
    Task InitializeAsync(CancellationToken token);
    Task NavigateAsync(string url, CancellationToken token);
    Task<PageSnapshot> ReadAsync(CancellationToken token);
    Task<PageSnapshot> ReadMetadataAsync(CancellationToken token) => ReadAsync(token);
    Task SignOutAsync(CancellationToken token) => throw new NotSupportedException("This browser cannot sign out of ChatGPT.");
    void ShowSignIn();
    Task ShowSignInFormAsync() { ShowSignIn(); return Task.CompletedTask; }
    bool SignInVisible => true;
    void HideSignIn();
}

internal sealed class ChatGptProvider : ITransportProvider
{
    public static readonly ProviderScope SignedInAccount = new("chatgpt", "hoodwin-webview-profile");
    readonly ISetupBrowser connectionHost, gameplayHost;
    readonly Func<ISetupBrowser> createPicker;
    readonly TimeSpan? recognitionTimeout;
    readonly Channel connection;
    public string DisplayName => "ChatGPT";
    public string HistoryName => "ChatGPT Web";
    public ProviderScope DefaultScope => SignedInAccount;
    public IDestinationChannel Connection => connection;
    public IDestinationChannel Gameplay { get; }

    public ChatGptProvider(ISetupBrowser connectionHost, ISetupBrowser gameplayHost, Func<ISetupBrowser> createPicker,
        TimeSpan? recognitionTimeout = null)
    {
        this.connectionHost = connectionHost;
        this.gameplayHost = gameplayHost;
        this.createPicker = createPicker;
        this.recognitionTimeout = recognitionTimeout;
        connection = new(connectionHost, recognitionTimeout);
        Gameplay = ReferenceEquals(connectionHost, gameplayHost) ? connection : new Channel(gameplayHost, recognitionTimeout);
    }

    IDestinationChannel ITransportProvider.OpenPicker() => OpenPicker();
    public Channel OpenPicker() => new(createPicker(), recognitionTimeout, metadataOnly: true);
    public Task<IReadOnlyList<ProviderAgent>> ListAgentsAsync(IDestinationChannel picker, ProviderScope scope, CancellationToken token) =>
        Task.FromResult<IReadOnlyList<ProviderAgent>>([]);
    public string? ParseConversationId(string input) => ParseId(input);

    public string DescribeProgress(ServiceProgress progress)
    {
        var check = progress.Kind switch { "introduction" => "new chat introduction", "game_end" => "session-end report",
            "game" => "game-session check", _ => "connection check" };
        return progress.Phase switch
        {
            ServicePhase.Preparing => "Preparing the " + check + "…",
            ServicePhase.WaitingForSend => "Preparing the " + check + ": waiting for ChatGPT's Send button…",
            ServicePhase.Sending => "Sending the " + check + "…",
            ServicePhase.ConfirmingSubmission => "Confirming that ChatGPT received the " + check + "…",
            ServicePhase.WaitingForResponse => "The " + check + " was received. Waiting for ChatGPT's completed response…",
            _ => "Observing the current " + check + "…"
        };
    }

    public static string? ParseId(string value)
    {
        value = value.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme != "https" || uri.Host != "chatgpt.com" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0) return null;
            var parts = uri.AbsolutePath.TrimEnd('/').Split('/');
            if (parts.Length != 3 || parts[1] != "c") return null;
            value = parts[2];
        }
        return Guid.TryParseExact(value, "D", out var id) ? id.ToString("D") : null;
    }

    public async Task<string?> PrepareCreationAsync(ChatSelection selection, bool explicitCreation, string dataDirectory, CancellationToken token)
    {
        string? replaceDraftKey = null;
        if (connection.LastPage is { Draft: true } page)
        {
            var draft = page.ServiceDraft;
            if (draft == null || !(draft.IsRequestedIntroduction || await draft.MatchesLocalRequestAsync(dataDirectory, token)))
                throw new DestinationUnavailableException("The new-chat page contains a draft or attachment. It was preserved. Select an existing chat instead.");
            if (!explicitCreation)
                throw new DestinationUnavailableException("A Hoodwin draft is on the new-chat page. Select + New chat and press FOX IT! to start a fresh connection.");
            replaceDraftKey = draft.Key;
        }
        return replaceDraftKey;
    }

    public async Task<CreatedConversation> CreateConversationAsync(ServiceCoordinator services, ProviderScope scope, string? preparation,
        TimeSpan timeout, CancellationToken token, Action<ServiceProgress> progress)
    {
        var receipt = await HandshakeDeadline.RunAsync(deadline => services.IntroduceAsync(deadline, progress, preparation), token, timeout);
        return new(receipt.ConversationId, receipt.MessageId);
    }

    public Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, CancellationToken token,
        Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null) =>
        ((IServiceBrowser)connectionHost).ExchangeAsync(request, checkpoint, token, progress, deadline);
    public Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent> progress,
        CancellationToken token) => ((IUserBrowser)gameplayHost).SendUserAsync(request, checkpoint, progress, token);
    public Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent> progress,
        CancellationToken token, Func<CancellationToken, Task> finishImages) =>
        ((IUserBrowser)gameplayHost).SendUserAsync(request, checkpoint, progress, token, finishImages);

    public Task DiscardUserDraftAsync(ServiceRequest request, CancellationToken token) =>
        ((IUserBrowser)gameplayHost).DiscardUserDraftAsync(request, token);

    internal sealed class Channel(ISetupBrowser host, TimeSpan? recognitionTimeout, bool metadataOnly = false) : IDestinationChannel
    {
        const int DefaultRecognitionTimeoutSeconds = 8;
        const int RecognitionPollIntervalMs = 500;
        public PageSnapshot? LastPage { get; private set; }
        public bool NeedsRecovery => host is IRecoverableBrowser { NeedsRecovery: true };
        public event Action? Failed
        {
            add { if (host is IRecoverableBrowser recovery) recovery.Failed += value; }
            remove { if (host is IRecoverableBrowser recovery) recovery.Failed -= value; }
        }
        public Task InitializeAsync(CancellationToken token) => host.InitializeAsync(token);
        internal Task SignOutAsync(CancellationToken token) => host.SignOutAsync(token);
        public bool ShowSignIn()
        {
            host.ShowSignIn();
            return false; // The browser stays open while the existing monitor observes sign-in.
        }
        public bool SignInVisible => host.SignInVisible;
        public async Task<bool> ShowSignInAsync()
        {
            await host.ShowSignInFormAsync();
            return false; // The picker monitor observes the result of the user's sign-in.
        }
        public void HideSignIn() => host.HideSignIn();
        public Task ReleaseAsync(CancellationToken token)
        {
            LastPage = null;
            if (host is IIdleBrowser idle) return idle.ReleaseAsync(token);
            if (host is IRecoverableBrowser recovery) return recovery.RecreateAsync(token);
            return Task.CompletedTask;
        }
        public void Dispose() => host.Dispose();
        public async Task<DestinationView> ReadAsync(CancellationToken token)
        {
            var page = await (metadataOnly ? host.ReadMetadataAsync(token) : host.ReadAsync(token));
            token.ThrowIfCancellationRequested();
            LastPage = page;
            var path = page.Path.TrimEnd('/');
            var id = path.StartsWith("/c/", StringComparison.Ordinal) ? ParseId(path["/c/".Length..]) : null;
            return new(page.State, page.Chats, id, path.Length == 0, page.PageTitle, page.ErrorMessage, page.WaitingForThread);
        }
        public async Task<DestinationView?> OpenAsync(ProviderScope scope, string? id, CancellationToken token, Action<string>? status = null)
        {
            if (scope != SignedInAccount || (id != null && ParseId(id) != id))
                throw new DestinationUnavailableException("The selected ChatGPT destination is invalid. Choose a chat again.");
            host.HideSignIn();
            status?.Invoke("Opening the selected ChatGPT page…");
            await host.NavigateAsync(id == null ? "https://chatgpt.com/" : "https://chatgpt.com/c/" + id, token);
            status?.Invoke("Waiting for the ChatGPT session and message composer…");
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var timeout = recognitionTimeout ?? TimeSpan.FromSeconds(DefaultRecognitionTimeoutSeconds);
            while (true)
            {
                var page = await ReadAsync(token);
                if (page.State != "loading" && !(metadataOnly && id != null && page.WaitingForThread && page.Matches(id))) return page;
                if (timer.Elapsed >= timeout) return null;
                await Task.Delay(RecognitionPollIntervalMs, token);
            }
        }
    }
}

internal sealed class DestinationUnavailableException(string message) : IOException(message);
