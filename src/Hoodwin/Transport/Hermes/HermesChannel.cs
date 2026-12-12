using System.Text.Json;

internal sealed record HermesReasoning(bool Available, string? Level, string? Effective);

internal sealed class HermesChannel(HermesAccess access, bool picker) : IDestinationChannel
{
    // The Webapp can spend five seconds probing the configured model before returning its capabilities.
    static readonly TimeSpan ModelInfoTimeout = TimeSpan.FromSeconds(8);
    static readonly TimeSpan TitleLookupTimeout = TimeSpan.FromSeconds(2);
    static readonly TimeSpan TitleRecheckInterval = TimeSpan.FromMinutes(1);
    HermesRpc? rpc;
    Uri? endpoint;
    string? profileHome, title;
    DateTimeOffset nextTitleCheck;
    public long TitleRevision { get; private set; }
    bool signedOut, releasing, createReasoning;
    public bool Exchanging { get; set; }
    public ProviderScope? Scope { get; private set; }
    public string? SessionId { get; private set; }
    public string? ProfileHome => profileHome;
    JsonElement profileModel;
    JsonValueKind ModelReasoningSupport => profileModel.Member("capabilities").Member("supports_reasoning").ValueKind;
    public bool ProfileReasoningUnknown => createReasoning && ModelReasoningSupport is not (JsonValueKind.True or JsonValueKind.False);
    HermesReasoning reasoning = new(false, null, null);
    public bool CanChooseEffort => reasoning.Available;
    public string? Effort => reasoning.Level;
    public string? EffectiveEffort => reasoning.Effective;
    public string? ProfileDefaultEffort { get; private set; }
    public bool Authenticated => rpc is { Closed: false } && !signedOut;
    public HermesRpc Rpc => rpc is { Closed: false } connected ? connected : throw UiMessage.Resource("FirstConnectHermes").AsException(text => new IOException(text));
    public bool NeedsRecovery => rpc?.Closed == true;
    public event Action? Failed;
    public Task InitializeAsync(CancellationToken token) => Task.CompletedTask;

    async Task ConnectAsync(ProviderScope scope, CancellationToken token)
    {
        var url = HermesAccess.Endpoint(scope.AccountOrEndpoint) ?? throw UiMessage.Resource("HermesUrlRules").AsException(text => new DestinationUnavailableException(text));
        if (url == endpoint && (signedOut || rpc is { Closed: false })) return;
        await ReleaseAsync(token);
        endpoint = url;
        try
        {
            var next = rpc = new(await access.DialAsync(url, token));
            var description = await next.DescribeAsync(token);
            createReasoning = description.Member("session_create").Member("parameters") is { ValueKind: JsonValueKind.Array } parameters &&
                parameters.EnumerateArray().Any(x => x.GetString() == "reasoning");
            next.Ended += Lost;
            if (!picker) next.Event += ObserveTitle;
        }
        catch (HermesSignInRequired) { signedOut = true; }
        catch { rpc?.Dispose(); rpc = null; throw; }
    }

    void Lost() { if (!releasing && !Exchanging) Failed?.Invoke(); }
    public async Task<IReadOnlyList<ProviderAgent>> AgentsAsync(ProviderScope scope, CancellationToken token)
    {
        await ConnectAsync(scope, token);
        if (signedOut) return [];
        var roster = await Rpc.CallAsync("profiles.list", new { include_sessions = false }, token);
        var agents = new List<ProviderAgent>();
        foreach (var row in roster.GetProperty("profiles").EnumerateArray())
        {
            if (row.Field("name") is not { Length: > 0 } name || agents.Any(a => a.Id == name)) continue;
            try
            {
                // Discovery includes metadata-only siblings. A scoped read verifies the route without attaching.
                await Rpc.CallAsync("session.list", new { profile = name, scope = "live", limit = 1, picker = false }, token);
                agents.Add(new(name, row.Field("display_name") is { Length: > 0 } label ? label : name));
            }
            catch (HermesRefusal ex) when (ex.Reason is "profile_mismatch" or "permission_denied" or "not_found" or "profile_unavailable") { }
        }
        return agents;
    }

    public async Task<DestinationView?> OpenAsync(ProviderScope scope, string? id, CancellationToken token, Action<UiMessage>? status = null)
    {
        await ConnectAsync(scope, token);
        if (signedOut) return SignInView();
        if (scope.AgentId == null) return new("unavailable", [], null, true, null);
        if (Scope != scope) { Scope = scope; SessionId = title = null; }
        if (picker)
        {
            var chats = await ListAsync(scope.AgentId, token);
            await ReadModelSupportAsync(null, token);
            if (CanChooseEffort)
            {
                using var lookup = CancellationTokenSource.CreateLinkedTokenSource(token);
                lookup.CancelAfter(ModelInfoTimeout);
                try
                {
                    var setting = await Rpc.CallAsync("config.get", new { profile = scope.AgentId, key = "reasoning" }, lookup.Token);
                    ProfileDefaultEffort = setting.Field("value");
                }
                catch (Exception ex) when (!token.IsCancellationRequested && ex is HermesRefusal or OperationCanceledException)
                { ProfileDefaultEffort = null; }
            }
            return new("signedIn", chats, null, true, null);
        }
        if (id == null || SessionId == id) return View();
        status?.Invoke(UiMessage.Resource("OpenHermesChat"));
        var resumed = await Rpc.CallAsync("session.resume", new { profile = scope.AgentId, session_id = id, omit_messages = true }, token);
        if (!resumed.Flag("messages_omitted") || resumed.Member("messages") is not { ValueKind: JsonValueKind.Array } rows || rows.GetArrayLength() != 0)
            throw UiMessage.Resource("HermesResumeUnconfirmed").AsException(text => new IOException(text));
        Bind(resumed, id);
        if (resumed.Member("pending") is { ValueKind: JsonValueKind.Array } queue &&
            queue.EnumerateArray().Any(p => p.Field("status") == "unknown"))
            throw UiMessage.Resource("HermesAdmission").AsException(text => new DestinationUnavailableException(text));
        var info = resumed.Member("info");
        await ReadModelSupportAsync(info, token);
        return View();
    }

    async Task<ChatChoice[]> ListAsync(string profile, CancellationToken token)
    {
        var chats = new Dictionary<string, ChatChoice>();
        void Merge(JsonElement response)
        {
            foreach (var row in response.GetProperty("sessions").EnumerateArray())
            {
                if (row.Field("source") is not ("cli" or "tui" or "gui" or "desktop" or "local") ||
                    row.Flag("read_only") || row.Member("writable").ValueKind == JsonValueKind.False ||
                    row.Field("session_id") is not { Length: > 0 } id) continue;
                chats[id] = new(id, row.Field("title") is { Length: > 0 } name ? name : id);
            }
        }
        Merge(await Rpc.CallAsync("session.list", new { profile, scope = "live", picker = false }, token));
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            var page = await Rpc.CallAsync("session.list", new { profile, scope = "stored", picker = false, cursor }, token);
            Merge(page);
            cursor = page.Field("next_cursor");
            if (cursor != null && !cursors.Add(cursor)) throw UiMessage.Resource("HermesChatCursor").AsException(text => new IOException(text));
        } while (cursor != null);
        Merge(await Rpc.CallAsync("session.list", new { profile, title = "Bot Chat", picker = false }, token));
        var duplicates = chats.Values.GroupBy(c => c.Title).Where(g => g.Skip(1).Any()).Select(g => g.Key).ToHashSet();
        return chats.Values.Select(c => duplicates.Contains(c.Title) ? c with { PickerLabel = $"{c.Title}   ·   {c.Id}" } : c).ToArray();
    }

    async Task ReadModelSupportAsync(JsonElement? session, CancellationToken token)
    {
        profileModel = default;
        if (!createReasoning) { reasoning = ReasoningFor(session); return; }
        using var lookup = CancellationTokenSource.CreateLinkedTokenSource(token);
        lookup.CancelAfter(ModelInfoTimeout);
        try
        {
            profileModel = await access.ProfileModelAsync(endpoint!, Scope!.AgentId!, lookup.Token);
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is IOException or System.Net.Http.HttpRequestException or OperationCanceledException)
        { }
        reasoning = ReasoningFor(session);
    }

    HermesReasoning ReasoningFor(JsonElement? session)
    {
        var configured = session == null || profileModel.Field("model") is { Length: > 0 } name &&
            name == session.Value.Field("model") && (profileModel.Field("provider") is not { Length: > 0 } route ||
            session.Value.Field("provider") is not { Length: > 0 } sessionRoute || sessionRoute == route);
        var effective = session?.Field("reasoning_effort_wire");
        var support = ModelReasoningSupport;
        bool available = configured && support is JsonValueKind.True or JsonValueKind.False
            ? support == JsonValueKind.True : !string.IsNullOrEmpty(effective);
        var level = session?.Field("reasoning_effort");
        return new(createReasoning && available && (session == null || level != null), level, effective);
    }

    public async Task<HermesReasoning> InspectReasoningAsync(string id, CancellationToken token)
    {
        var profile = Scope?.AgentId ?? throw UiMessage.Resource("ChooseHermesProfile").AsException(text => new IOException(text));
        var info = await Rpc.CallAsync("session.info", new { profile, session_id = id }, token);
        if (info.Field("profile_name") != profile) throw UiMessage.Resource("HermesProfileFailed").AsException(text => new IOException(text));
        return ReasoningFor(info);
    }

    public async Task SetEffortAsync(string effort, CancellationToken token)
    {
        if (!CanChooseEffort || SessionId == null || !HermesProvider.ValidEffort(effort)) throw UiMessage.Resource("ReasoningUnavailable").AsException(text => new IOException(text));
        var result = await Rpc.CallAsync("config.set", new { profile = Scope!.AgentId, session_id = SessionId, scope = "session", key = "reasoning", value = effort }, token);
        if (result.Field("key") != "reasoning" || result.Field("scope") != "session" || result.Field("value") != effort)
            throw UiMessage.Resource("HermesEffortFailed").AsException(text => new IOException(text));
        reasoning = await InspectReasoningAsync(SessionId, token);
        if (effort != "reset" && reasoning.Level != effort)
            throw UiMessage.Resource("HermesEffortMismatch").AsException(text => new IOException(text));
    }

    public async Task<string> CreateAsync(string? effort, CancellationToken token)
    {
        var created = await Rpc.CallAsync("session.create", new { profile = Scope!.AgentId, source = "gui",
            request_id = Guid.NewGuid().ToString("N"), reasoning = effort }, token);
        // Save the durable selection before any further RPC, including the history-free resume and handshake.
        var id = created.Field("session_id");
        var storedId = created.Field("stored_session_id");
        if (string.IsNullOrEmpty(id) || id != storedId)
        {
            var reference = string.IsNullOrEmpty(id) ? storedId : id;
            var reason = UiMessage.Resource("HermesCreationFailed");
            if (!string.IsNullOrEmpty(reference)) reason = UiMessage.Resource("MessageDetail", reason, UiMessage.Resource("ReportedId", reference));
            throw UiMessage.Resource("MessageDetail", reason, UiMessage.Resource("CheckChatList")).AsException(text => new DestinationUnavailableException(text));
        }
        return id;
    }

    void Bind(JsonElement result, string expected)
    {
        var info = result.Member("info");
        if (result.Field("session_id") != expected || result.Field("stored_session_id") != expected ||
            info.Field("profile_name") != Scope!.AgentId || info.Field("profile_id") is not { Length: > 0 } home ||
            info.Flag("read_only") || info.Member("writable").ValueKind == JsonValueKind.False ||
            info.Field("source") is not ("cli" or "tui" or "gui" or "desktop" or "local"))
            throw UiMessage.Resource("HermesProfileOrChatUnavailable").AsException(text => new DestinationUnavailableException(text));
        SessionId = expected;
        profileHome = home;
        title = info.Field("title") is { Length: > 0 } storedTitle ? storedTitle : null;
        TitleRevision++;
        nextTitleCheck = default;
    }

    void ObserveTitle(JsonElement frame, int frameBytes)
    {
        if (SessionId == null || frame.Field("session_id") != SessionId) return;
        switch (frame.Field("type"))
        {
            case "session.info":
                ReadTitle(frame.Member("payload"));
                break;
            case "session.updated":
            case "session.replay_gap":
                // A mutation receipt may describe a branch. Read metadata for the bound session.
                TitleRevision++;
                nextTitleCheck = default;
                break;
        }
    }

    void ReadTitle(JsonElement info)
    {
        if (info.Field("profile_name") == Scope?.AgentId && info.Field("profile_id") == profileHome &&
            info.Field("title") is { } name && !string.IsNullOrWhiteSpace(name))
            RememberTitle(name);
    }

    public void RememberTitle(string name)
    {
        title = name;
        TitleRevision++;
        nextTitleCheck = DateTimeOffset.UtcNow + TitleRecheckInterval;
    }

    DestinationView View() => new("signedIn", title == null || SessionId == null ? [] : [new(SessionId, title)], SessionId, SessionId == null, title);
    static DestinationView SignInView() => new("signIn", [], null, true, null);
    public async Task<DestinationView> ReadAsync(CancellationToken token)
    {
        if (signedOut) return SignInView();
        if (SessionId is { } id && rpc is { Closed: false } connection && DateTimeOffset.UtcNow >= nextTitleCheck)
        {
            var revision = TitleRevision;
            nextTitleCheck = DateTimeOffset.UtcNow + TitleRecheckInterval;
            using var lookup = CancellationTokenSource.CreateLinkedTokenSource(token);
            lookup.CancelAfter(TitleLookupTimeout);
            try
            {
                var info = await connection.CallAsync("session.info", new { profile = Scope!.AgentId, session_id = id }, lookup.Token);
                if (connection == rpc && revision == TitleRevision) ReadTitle(info);
            }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is IOException or OperationCanceledException or System.Net.WebSockets.WebSocketException)
            { /* Optional metadata can be retried while the session stays usable. */ }
        }
        return View();
    }
    CancellationTokenSource? login;
    public async Task<PickerSignInResult> SignInToPickerAsync(CancellationToken token)
    {
        if (endpoint == null || login != null) return new(PickerSignInState.Cancelled);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        login = lifetime;
        bool completed;
        try { completed = await access.SignInAsync(endpoint, token: lifetime.Token); }
        finally { login = null; }
        if (!completed) return new(PickerSignInState.Cancelled);
        await ReleaseAsync(token);
        return new(PickerSignInState.Recheck, UiMessage.Resource("HermesStillOut"));
    }
    public bool ShowSignIn() => endpoint != null && access.SignInAsync(endpoint, modal: true).GetAwaiter().GetResult();
    public void HideSignIn() => login?.Cancel();
    public Task ReleaseAsync(CancellationToken token)
    {
        HideSignIn();
        releasing = true;
        if (rpc != null) { rpc.Ended -= Lost; rpc.Event -= ObserveTitle; rpc.Dispose(); rpc = null; }
        Scope = null;
        SessionId = title = profileHome = null;
        reasoning = new(false, null, null);
        profileModel = default;
        endpoint = null;
        ProfileDefaultEffort = null;
        signedOut = releasing = false;
        return Task.CompletedTask;
    }
    public void Dispose() { _ = ReleaseAsync(default); if (!picker) access.Dispose(); }
}
