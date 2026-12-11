using System.Text.Json;

internal sealed class OpenClawChannel(OpenClawAccess access, bool picker) : IDestinationChannel
{
    const int PageSize = 100;
    internal const int ImageHydrationLimitBytes = 6 * 1024 * 1024;
    static readonly string[] RequiredMethods = ["agents.list", "sessions.list", "sessions.describe", "sessions.messages.subscribe", "chat.send", "chat.abort"];
    OpenClawRpc? rpc;
    Uri? endpoint;
    HashSet<string> methods = [];
    bool canWrite, authRequired, invalidated;
    IReadOnlyList<ProviderAgent> visibleAgents = [];
    DestinationView view = new("loading", [], null, true, null);
    public event Action? Failed;
    public bool NeedsRecovery => rpc?.Closed == true && !authRequired;
    internal OpenClawAccess Access => access;
    internal OpenClawRpc Rpc => rpc ?? throw UiMessage.Resource("FirstConnectClaw").AsException(text => new IOException(text));
    internal ProviderScope? Scope { get; private set; }
    internal string? SessionKey => view.ConversationId;
    internal string? ExpectedSessionId { get; set; }
    internal bool CanCreate => canWrite && methods.Contains("sessions.create");
    internal bool CanEdit => canWrite && methods.Contains("sessions.patch");
    internal bool Authenticated { get; private set; }
    internal bool CanSend { get; private set; }
    internal bool PairingPending { get; private set; }
    internal bool CreationDispatched { get; private set; }
    internal int MaxImageBytes { get; private set; }
    internal OpenClawReasoning? CurrentReasoning { get; private set; }
    internal OpenClawReasoning? AgentReasoning => visibleAgents.FirstOrDefault(agent => agent.Id == Scope?.AgentId)?.OpenClawReasoning;
    internal UiMessage AccessNotice { get; private set; } = UiMessage.Resource("AuthorizeGateway");
    internal static IEnumerable<JsonElement> Items(JsonElement value) => value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
    static HashSet<string> Strings(JsonElement value) => Items(value).Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToHashSet();
    public Task InitializeAsync(CancellationToken token) => Task.CompletedTask;

    async Task<bool> ConnectAsync(ProviderScope scope, CancellationToken token, bool explicitSignIn = false, OpenClawCredential? supplied = null)
    {
        var target = OpenClawAccess.Endpoint(scope.AccountOrEndpoint) ?? throw UiMessage.Resource("ClawUrlNeeded").AsException(text => new IOException(text));
        if (endpoint == target && rpc is { Closed: false } && !authRequired) return true;
        CloseSocket();
        Authenticated = CanSend = PairingPending = canWrite = false;
        endpoint = target;
        var socket = rpc = new();
        try
        {
            var challenge = await socket.ReadChallengeAsync(target, token);
            if (!explicitSignIn && access.RequiresSignIn(target))
            {
                CloseSocket();
                authRequired = true;
                AccessNotice = UiMessage.Resource("SignedOutGateway");
                return false;
            }
            var hello = await socket.CallAsync("connect", access.Connect(target, challenge, supplied), token);
            if (hello.Field("type") != "hello-ok" || hello.Number("protocol") != OpenClawAccess.Protocol)
                throw UiMessage.Resource("ClawProtocol").AsException(text => new IOException(text));
            var auth = hello.Member("auth");
            var scopes = Strings(auth.Member("scopes"));
            Authenticated = auth.Field("role") == "operator";
            canWrite = scopes.Contains("operator.write") || scopes.Contains("operator.admin");
            CanSend = Authenticated && (canWrite || scopes.Contains("operator.sessions.write"));
            if (!CanSend && !(Authenticated && scopes.Contains("operator.read")))
                throw UiMessage.Resource("ClawScope").AsException(text => new IOException(text));
            if (!CanSend && !picker) throw UiMessage.Resource("ReadOnlyClaw").AsException(text => new IOException(text));
            var features = hello.Member("features");
            methods = Strings(features.Member("methods"));
            if (!methods.Contains("agents.list") || !methods.Contains("sessions.list"))
                throw UiMessage.Resource("ClawLists").AsException(text => new IOException(text));
            if (CanSend && (RequiredMethods.Except(methods).Any() || !Strings(features.Member("capabilities")).Contains("chat-input-custody-v1") ||
                !new[] { "chat", "session.message" }.All(Strings(features.Member("events")).Contains)))
                throw UiMessage.Resource("ClawCaps").AsException(text => new IOException(text));
            var policy = hello.Member("policy");
            if (policy.Number("maxPayload") is not (> 0 and <= int.MaxValue))
                throw UiMessage.Resource("ClawFrameLimit").AsException(text => new IOException(text));
            socket.FrameLimit = (int)policy.Number("maxPayload")!.Value;
            var attachments = policy.Member("attachments");
            MaxImageBytes = (int)Math.Clamp(Math.Min(attachments.Number("maxBytes") ?? ImageHydrationLimitBytes,
                attachments.Number("maxImageBytes") ?? ImageHydrationLimitBytes), 0, ImageHydrationLimitBytes);
            token.ThrowIfCancellationRequested();
            if (auth.Field("deviceToken") is { Length: > 0 } grant) access.SaveCredential(target, "deviceToken", grant);
            else if (supplied != null) access.SaveCredential(target, supplied.Kind, supplied.Value);
            if (explicitSignIn) access.CompleteSignIn(target);
            authRequired = invalidated = false;
            socket.Event += ObserveLifecycle;
            socket.Ended += Ended;
            return true;
        }
        catch (OpenClawRefusal ex) when (ex.Authorization)
        {
            CloseSocket();
            authRequired = true;
            PairingPending = ex.PairingPending;
            AccessNotice = PairingPending ? UiMessage.Resource("PairPending") :
                UiMessage.WithDetail("ClawAccessDenied", ex);
            return false;
        }
        catch { CloseSocket(); throw; }
    }

    internal async Task<IReadOnlyList<ProviderAgent>> AgentsAsync(ProviderScope scope, CancellationToken token)
    {
        Scope = scope;
        if (!await ConnectAsync(scope, token)) return [];
        JsonElement list;
        try { list = await Rpc.CallAsync("agents.list", new { }, token); }
        catch (OpenClawRefusal ex) { throw UiMessage.WithDetail("ClawAgentsRead", ex).AsException(text => new IOException(text, ex)); }
        return visibleAgents = Items(list.Member("agents")).Where(x => x.Field("id") is { Length: > 0 } && x.Field("status") != "degraded")
            .Select(x => new ProviderAgent(x.Field("id")!, x.Field("name") ?? x.Field("id")!) { OpenClawReasoning = OpenClawReasoning.Read(x) }).ToArray();
    }
    public async Task<DestinationView?> OpenAsync(ProviderScope scope, string? id, CancellationToken token, Action<UiMessage>? status = null)
    {
        Scope = scope;
        if (authRequired || !await ConnectAsync(scope, token)) return view = new("signIn", [], null, true, null);
        if (picker && visibleAgents.Count == 0) throw UiMessage.Resource("NoVisibleAgents").AsException(text => new DestinationUnavailableException(text));
        if (string.IsNullOrWhiteSpace(scope.AgentId)) throw UiMessage.Resource("ChooseClawAgent").AsException(text => new DestinationUnavailableException(text));
        if (!picker && id != null)
        {
            var row = await DescribeAsync(id, token);
            var subscription = await Rpc.CallAsync("sessions.messages.subscribe", new { key = id, agentId = scope.AgentId }, token);
            if (!subscription.Flag("subscribed") || subscription.Field("key") != id || subscription.Field("agentId") != scope.AgentId)
                throw UiMessage.Resource("ClawSubFailed").AsException(text => new IOException(text));
            view = new("signedIn", [row], id, false, row.Title);
            CurrentReasoning = row.OpenClawReasoning;
        }
        else
        {
            var chats = picker ? await ListAsync(token) : [];
            view = new("signedIn", chats, null, true, null);
        }
        return view;
    }

    internal async Task<ChatChoice> DescribeAsync(string key, CancellationToken token)
    {
        if (invalidated || ExpectedSessionId == null) throw Replaced();
        JsonElement reply;
        try { reply = await Rpc.CallAsync("sessions.describe", new { key, agentId = Scope!.AgentId, includeDerivedTitles = false, includeLastMessage = false }, token); }
        catch (OpenClawRefusal)
        {
            invalidated = true;
            throw Replaced();
        }
        var row = Chat(reply.Member("session"));
        if (invalidated || row == null || row.Id != key || row.BackingSessionId != ExpectedSessionId)
        { invalidated = true; throw Replaced(); }
        return row;
    }
    internal static DestinationUnavailableException Replaced() =>
        UiMessage.Resource("ClawSessionChanged").AsException(text => new DestinationUnavailableException(text));

    ChatChoice? Chat(JsonElement row)
    {
        if (row.Field("key") is not { Length: > 0 } key || row.Field("sessionId") is not { Length: > 0 } sid ||
            row.Field("agentId") != Scope?.AgentId || row.Flag("archived") || CanSend && row.Field("sendDisabledReason") is { Length: > 0 }) return null;
        var title = row.Field("displayName") ?? row.Field("label") ?? key;
        return new(key, title) { BackingSessionId = sid, OpenClawReasoning = OpenClawReasoning.Read(row) };
    }

    async Task<ChatChoice[]> ListAsync(CancellationToken token)
    {
        var rows = new Dictionary<string, ChatChoice>();
        long offset = 0;
        while (true)
        {
            JsonElement page;
            try
            {
                page = await Rpc.CallAsync("sessions.list", new { agentId = Scope!.AgentId, includeGlobal = true, excludeSystem = true,
                    includeDerivedTitles = false, includeLastMessage = false, limit = PageSize, offset }, token);
            }
            catch (OpenClawRefusal ex)
            {
                throw UiMessage.WithDetail("ClawSessionsRead", ex).AsException(text => new IOException(text, ex));
            }
            foreach (var item in Items(page.Member("sessions")))
                if (Chat(item) is { } row) rows[row.Id] = row;
            if (!page.Flag("hasMore")) break;
            var next = page.Number("nextOffset");
            if (next == null || next <= offset) throw UiMessage.Resource("ClawCursor").AsException(text => new IOException(text));
            offset = next.Value;
        }
        return rows.Values.GroupBy(c => c.Title).SelectMany(group => group.Count() == 1 ? group.AsEnumerable() :
            group.Select(c => c with { PickerLabel = c.Title + " · " + c.Id })).ToArray();
    }

    internal async Task ApplyEffortAsync(string effort, CancellationToken token)
    {
        if (SessionKey is not { } key || !CanEdit) throw UiMessage.Resource("ReasoningUnavailable").AsException(text => new IOException(text));
        var current = await DescribeAsync(key, token);
        if (current.OpenClawReasoning?.Allows(effort) != true)
            throw UiMessage.Resource("ClawChatEffort").AsException(text => new IOException(text));
        var level = effort == OpenClawReasoning.Reset ? null : effort;
        await Rpc.CallAsync("sessions.patch", new Dictionary<string, string?> {
            ["key"] = key, ["agentId"] = Scope!.AgentId, ["expectedSessionId"] = ExpectedSessionId, ["thinkingLevel"] = level
        }, token);
        CurrentReasoning = (await DescribeAsync(key, token)).OpenClawReasoning;
        if (CurrentReasoning?.Level != level)
            throw UiMessage.Resource("ClawEffortFailed").AsException(text => new IOException(text));
    }

    internal async Task<CreatedConversation> CreateAsync(string? effort, CancellationToken token)
    {
        if (!CanCreate) throw UiMessage.Resource("NoClawCreate").AsException(text => new DestinationUnavailableException(text));
        if (effort == OpenClawReasoning.Reset) effort = null;
        if (effort != null)
        {
            await AgentsAsync(Scope!, token);
            if (AgentReasoning?.Allows(effort) != true)
                throw UiMessage.Resource("ClawNewEffort").AsException(text => new IOException(text));
        }
        JsonElement reply;
        try
        {
            reply = await Rpc.CallAsync("sessions.create", new { agentId = Scope!.AgentId, idempotencyKey = OpenClawRpc.NewId(),
                thinkingLevel = effort, displayName = "Hoodwin Chat" }, token, () => CreationDispatched = true);
        }
        catch (OpenClawRefusal ex)
        {
            throw UiMessage.WithDetail("GatewayDeclined", ex).AsException(text => new DestinationUnavailableException(text));
        }
        catch (Exception ex) when (CreationDispatched && ex is IOException or OperationCanceledException or System.Net.WebSockets.WebSocketException)
        {
            throw UiMessage.WithDetail("ClawRetryCreate", ex).AsException(text => new DestinationUnavailableException(text));
        }
        finally { CreationDispatched = false; }
        var key = reply.Field("key");
        var sid = reply.Field("sessionId");
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(sid))
        {
            var reason = UiMessage.Resource("ClawCheckCreated");
            if (key != null) reason = UiMessage.Resource("MessageDetail", reason, UiMessage.Resource("ReportedKey", key));
            if (sid != null) reason = UiMessage.Resource("MessageDetail", reason, UiMessage.Resource("ReportedSession", sid));
            throw reason.AsException(text => new DestinationUnavailableException(text));
        }
        ExpectedSessionId = sid;
        return new(key) { BackingSessionId = sid };
    }

    void ObserveLifecycle(string name, JsonElement payload)
    {
        if (SessionKey == null || Scope?.AgentId is not { } selected || payload.Field("sessionKey") != SessionKey) return;
        if (payload.Field("agentId") is { } agent ? agent != selected : !SessionKey.StartsWith("agent:" + selected + ":", StringComparison.Ordinal)) return;
        if (name == "socket.drain" || name == "session.message" && payload.Member("session").Field("sessionId") is { } sid && sid != ExpectedSessionId)
            invalidated = true;
    }
    internal bool Exchanging { get; set; }
    internal bool SessionChanged => invalidated;
    void Ended() { if (!Exchanging) Failed?.Invoke(); }
    public Task<DestinationView> ReadAsync(CancellationToken token) => Task.FromResult(invalidated ? new DestinationView("unavailable", [], null, false, null) : view);
    public bool ShowSignIn()
    {
        if (endpoint == null || Scope is not { } scope) return false;
        using var form = CreateSignInForm(scope, endpoint);
        return form.RunAsync(modal: true).GetAwaiter().GetResult();
    }
    OpenClawSignInForm? login;
    public bool HasPickerAuthorization => Authenticated;
    public async Task<PickerSignInResult> SignInToPickerAsync(CancellationToken token)
    {
        if (endpoint == null || Scope is not { } scope || login != null) return new(PickerSignInState.Cancelled);
        using var form = CreateSignInForm(scope, endpoint);
        login = form;
        try { return new(await form.RunAsync() ? PickerSignInState.Recheck : PickerSignInState.Cancelled); }
        finally { login = null; }
    }
    OpenClawSignInForm CreateSignInForm(ProviderScope scope, Uri target) => new(target, access.RequiresSignIn(target), this,
        (credential, token) => ConnectAsync(scope, token, explicitSignIn: true, supplied: credential));
    public void HideSignIn() => login?.Close();
    void CloseSocket()
    {
        if (rpc == null) return;
        rpc.Ended -= Ended;
        rpc.Event -= ObserveLifecycle;
        rpc.Dispose(); rpc = null;
    }
    public Task ReleaseAsync(CancellationToken token) { Dispose(); return Task.CompletedTask; }
    public void Dispose()
    {
        HideSignIn();
        CloseSocket();
        Scope = null; ExpectedSessionId = null; Authenticated = authRequired = invalidated = false; visibleAgents = []; CurrentReasoning = null;
        view = new("loading", [], null, true, null);
    }
}
