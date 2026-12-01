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
    internal int MaxImageBytes { get; private set; }
    internal OpenClawReasoning? CurrentReasoning { get; private set; }
    internal OpenClawReasoning? AgentReasoning => visibleAgents.FirstOrDefault(agent => agent.Id == Scope?.AgentId)?.OpenClawReasoning;
    internal string AccessMessage { get; private set; } = "Authorize GameFox on this Gateway.";
    internal static IEnumerable<JsonElement> Items(JsonElement value) => value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
    static HashSet<string> Strings(JsonElement value) => Items(value).Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToHashSet();
    public Task InitializeAsync(CancellationToken token) => Task.CompletedTask;

    async Task<bool> ConnectAsync(ProviderScope scope, CancellationToken token)
    {
        var target = OpenClawAccess.Endpoint(scope.AccountOrEndpoint) ?? throw new IOException("Enter a valid Gateway WebSocket URL.");
        if (endpoint == target && rpc is { Closed: false } && !authRequired) return true;
        CloseSocket();
        endpoint = target;
        var socket = rpc = new();
        try
        {
            var hello = await socket.ConnectAsync(target, access, token);
            if (hello.Field("type") != "hello-ok" || hello.Number("protocol") != OpenClawAccess.Protocol)
                throw new IOException("This endpoint does not support OpenClaw Gateway protocol v4.");
            var features = hello.Member("features");
            methods = Strings(features.Member("methods"));
            if (RequiredMethods.Except(methods).Any() || !Strings(features.Member("capabilities")).Contains("chat-input-custody-v1") ||
                !new[] { "chat", "session.message" }.All(Strings(features.Member("events")).Contains))
                throw new IOException("The Gateway lacks the required session, input custody or live reply capabilities.");
            var auth = hello.Member("auth");
            var scopes = Strings(auth.Member("scopes"));
            canWrite = scopes.Contains("operator.write") || scopes.Contains("operator.admin");
            if (auth.Field("role") != "operator" || !(canWrite || scopes.Contains("operator.sessions.write")))
                throw new IOException("The authorized OpenClaw operator cannot send messages. Check its granted scopes.");
            var policy = hello.Member("policy");
            if (policy.Number("maxPayload") is not (> 0 and <= int.MaxValue))
                throw new IOException("OpenClaw did not provide a usable WebSocket frame limit.");
            socket.FrameLimit = (int)policy.Number("maxPayload")!.Value;
            var attachments = policy.Member("attachments");
            MaxImageBytes = (int)Math.Clamp(Math.Min(attachments.Number("maxBytes") ?? ImageHydrationLimitBytes,
                attachments.Number("maxImageBytes") ?? ImageHydrationLimitBytes), 0, ImageHydrationLimitBytes);
            if (auth.Field("deviceToken") is { Length: > 0 } grant) access.SaveCredential(target, "deviceToken", grant);
            authRequired = invalidated = false;
            socket.Event += ObserveLifecycle;
            socket.Ended += Ended;
            return true;
        }
        catch (OpenClawRefusal ex) when (ex.Authorization)
        {
            CloseSocket();
            authRequired = true;
            AccessMessage = ex.Message + " Approve the GameFox device in OpenClaw and refresh, or enter a Gateway credential.";
            return false;
        }
        catch { CloseSocket(); throw; }
    }

    internal async Task<IReadOnlyList<ProviderAgent>> AgentsAsync(ProviderScope scope, CancellationToken token)
    {
        Scope = scope;
        if (!await ConnectAsync(scope, token)) return [];
        var list = await Rpc.CallAsync("agents.list", new { }, token);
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
            row.Field("agentId") != Scope?.AgentId || row.Flag("archived") || row.Field("sendDisabledReason") is { Length: > 0 }) return null;
        var title = row.Field("displayName") ?? row.Field("label") ?? key;
        return new(key, title) { BackingSessionId = sid, OpenClawReasoning = OpenClawReasoning.Read(row) };
    }

    async Task<ChatChoice[]> ListAsync(CancellationToken token)
    {
        var rows = new Dictionary<string, ChatChoice>();
        long offset = 0;
        while (true)
        {
            var page = await Rpc.CallAsync("sessions.list", new { agentId = Scope!.AgentId, includeGlobal = true, excludeSystem = true,
                includeDerivedTitles = false, includeLastMessage = false, limit = PageSize, offset }, token);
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
        var reply = await Rpc.CallAsync("sessions.create", new { agentId = Scope!.AgentId, idempotencyKey = OpenClawRpc.NewId(),
            thinkingLevel = effort, displayName = "GameFox Chat" }, token);
        if (reply.Field("key") is not { Length: > 0 } key || reply.Field("sessionId") is not { Length: > 0 } sid)
            throw new IOException("The Gateway did not confirm the new session.");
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
    public bool ShowSignIn() => endpoint != null && access.Prompt(endpoint);
    public void HideSignIn() { }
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
        CloseSocket();
        Scope = null; ExpectedSessionId = null; authRequired = invalidated = false; visibleAgents = []; CurrentReasoning = null;
        view = new("loading", [], null, true, null);
    }
}
