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
    internal OpenClawRpc Rpc => rpc ?? throw new IOException("Connect to OpenClaw first.");
    internal ProviderScope? Scope { get; private set; }
    internal string? SessionKey => view.ConversationId;
    internal string? ExpectedSessionId { get; set; }
    internal bool CanCreate => canWrite && methods.Contains("sessions.create");
    internal bool CanEdit => canWrite && methods.Contains("sessions.patch");
    internal bool Authenticated { get; private set; }
    internal bool CanSend { get; private set; }
    internal const string ReadOnlyMessage = "OpenClaw granted read-only access. Sending requires write permission on this Gateway.";
    internal bool PairingPending { get; private set; }
    internal bool CreationDispatched { get; private set; }
    internal int MaxImageBytes { get; private set; }
    internal OpenClawReasoning? CurrentReasoning { get; private set; }
    internal OpenClawReasoning? AgentReasoning => visibleAgents.FirstOrDefault(agent => agent.Id == Scope?.AgentId)?.OpenClawReasoning;
    internal string AccessMessage { get; private set; } = "Authorize Hoodwin on this Gateway.";
    internal static IEnumerable<JsonElement> Items(JsonElement value) => value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
    static HashSet<string> Strings(JsonElement value) => Items(value).Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToHashSet();
    public Task InitializeAsync(CancellationToken token) => Task.CompletedTask;

    async Task<bool> ConnectAsync(ProviderScope scope, CancellationToken token, bool explicitSignIn = false, OpenClawCredential? supplied = null)
    {
        var target = OpenClawAccess.Endpoint(scope.AccountOrEndpoint) ?? throw new IOException("Enter a valid Gateway WebSocket URL.");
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
                AccessMessage = "Signed out of this Gateway. Choose Sign in to authorize Hoodwin.";
                return false;
            }
            var hello = await socket.CallAsync("connect", access.Connect(target, challenge, supplied), token);
            if (hello.Field("type") != "hello-ok" || hello.Number("protocol") != OpenClawAccess.Protocol)
                throw new IOException("This endpoint does not support OpenClaw Gateway protocol v4.");
            var auth = hello.Member("auth");
            var scopes = Strings(auth.Member("scopes"));
            Authenticated = auth.Field("role") == "operator";
            canWrite = scopes.Contains("operator.write") || scopes.Contains("operator.admin");
            CanSend = Authenticated && (canWrite || scopes.Contains("operator.sessions.write"));
            if (!CanSend && !(Authenticated && scopes.Contains("operator.read")))
                throw new IOException("The OpenClaw Gateway granted insufficient access to send messages. Check this device's operator permissions and choose Test.");
            if (!CanSend && !picker) throw new IOException(ReadOnlyMessage);
            var features = hello.Member("features");
            methods = Strings(features.Member("methods"));
            if (!methods.Contains("agents.list") || !methods.Contains("sessions.list"))
                throw new IOException("The OpenClaw Gateway does not provide the agent and session lists.");
            if (CanSend && (RequiredMethods.Except(methods).Any() || !Strings(features.Member("capabilities")).Contains("chat-input-custody-v1") ||
                !new[] { "chat", "session.message" }.All(Strings(features.Member("events")).Contains)))
                throw new IOException("The Gateway lacks the required session, input custody or live reply capabilities.");
            var policy = hello.Member("policy");
            if (policy.Number("maxPayload") is not (> 0 and <= int.MaxValue))
                throw new IOException("OpenClaw did not provide a usable WebSocket frame limit.");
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
            AccessMessage = PairingPending ? "Pairing pending. Approve the Hoodwin device in OpenClaw, then select Sign in again." :
                "OpenClaw Gateway access denied. Use Sign in to enter a Gateway token or password. " + ex.Message;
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
        catch (OpenClawRefusal ex) { throw new IOException("Cannot read the OpenClaw agent list. Check the operator's permissions. " + ex.Message, ex); }
        return visibleAgents = Items(list.Member("agents")).Where(x => x.Field("id") is { Length: > 0 } && x.Field("status") != "degraded")
            .Select(x => new ProviderAgent(x.Field("id")!, x.Field("name") ?? x.Field("id")!) { OpenClawReasoning = OpenClawReasoning.Read(x) }).ToArray();
    }
    public async Task<DestinationView?> OpenAsync(ProviderScope scope, string? id, CancellationToken token, Action<string>? status = null)
    {
        Scope = scope;
        if (authRequired || !await ConnectAsync(scope, token)) return view = new("signIn", [], null, true, null);
        if (picker && visibleAgents.Count == 0) throw new DestinationUnavailableException("This Gateway has no visible agents available.");
        if (string.IsNullOrWhiteSpace(scope.AgentId)) throw new DestinationUnavailableException("Choose a visible OpenClaw agent.");
        if (!picker && id != null)
        {
            var row = await DescribeAsync(id, token);
            var subscription = await Rpc.CallAsync("sessions.messages.subscribe", new { key = id, agentId = scope.AgentId }, token);
            if (!subscription.Flag("subscribed") || subscription.Field("key") != id || subscription.Field("agentId") != scope.AgentId)
                throw new IOException("OpenClaw did not confirm the selected session subscription.");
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
    internal static DestinationUnavailableException Replaced() => new("This OpenClaw session changed or is unavailable. Choose the conversation again in the main window.");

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
                throw new IOException("Cannot read sessions for this OpenClaw agent. Check permissions or choose another agent. " + ex.Message, ex);
            }
            foreach (var item in Items(page.Member("sessions")))
                if (Chat(item) is { } row) rows[row.Id] = row;
            if (!page.Flag("hasMore")) break;
            var next = page.Number("nextOffset");
            if (next == null || next <= offset) throw new IOException("Invalid OpenClaw session list cursor.");
            offset = next.Value;
        }
        return rows.Values.GroupBy(c => c.Title).SelectMany(group => group.Count() == 1 ? group.AsEnumerable() :
            group.Select(c => c with { PickerLabel = c.Title + " · " + c.Id })).ToArray();
    }

    internal async Task ApplyEffortAsync(string effort, CancellationToken token)
    {
        if (SessionKey is not { } key || !CanEdit) throw new IOException("Reasoning selection is unavailable for this chat.");
        var current = await DescribeAsync(key, token);
        if (current.OpenClawReasoning?.Allows(effort) != true)
            throw new IOException("This chat does not support the selected reasoning level.");
        var level = effort == OpenClawReasoning.Reset ? null : effort;
        await Rpc.CallAsync("sessions.patch", new Dictionary<string, string?> {
            ["key"] = key, ["agentId"] = Scope!.AgentId, ["expectedSessionId"] = ExpectedSessionId, ["thinkingLevel"] = level
        }, token);
        CurrentReasoning = (await DescribeAsync(key, token)).OpenClawReasoning;
        if (CurrentReasoning?.Level != level)
            throw new IOException("OpenClaw did not confirm the requested reasoning level.");
    }

    internal async Task<CreatedConversation> CreateAsync(string? effort, CancellationToken token)
    {
        if (!CanCreate) throw new DestinationUnavailableException("This operator cannot create OpenClaw sessions.");
        if (effort == OpenClawReasoning.Reset) effort = null;
        if (effort != null)
        {
            await AgentsAsync(Scope!, token);
            if (AgentReasoning?.Allows(effort) != true)
                throw new IOException("This agent does not support the selected reasoning level for new chats.");
        }
        JsonElement reply;
        try
        {
            reply = await Rpc.CallAsync("sessions.create", new { agentId = Scope!.AgentId, idempotencyKey = OpenClawRpc.NewId(),
                thinkingLevel = effort, displayName = "Hoodwin Chat" }, token, () => CreationDispatched = true);
        }
        catch (OpenClawRefusal ex)
        {
            throw new DestinationUnavailableException("The Gateway declined session creation. " + ex.Message);
        }
        catch (Exception ex) when (CreationDispatched && ex is IOException or OperationCanceledException or System.Net.WebSockets.WebSocketException)
        {
            throw new DestinationUnavailableException("OpenClaw creation was not confirmed. Check the session list before trying again. " + ex.Message);
        }
        finally { CreationDispatched = false; }
        var key = reply.Field("key");
        var sid = reply.Field("sessionId");
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(sid))
            throw new DestinationUnavailableException("OpenClaw creation was not confirmed. Check the session list." +
                (key == null ? "" : " Reported key: " + key) + (sid == null ? "" : " Reported session ID: " + sid));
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
    internal async Task<bool> SignInAsync()
    {
        if (endpoint == null || Scope is not { } scope || login != null) return false;
        using var form = CreateSignInForm(scope, endpoint);
        login = form;
        try { return await form.RunAsync(); }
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
