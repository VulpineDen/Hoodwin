using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal sealed class CodexProvider(CodexCli cli, string dataDirectory, string? temporaryDirectory = null) : ITransportProvider
{
    internal const string Id = "codex";
    internal static readonly ProviderScope Local = new(Id, "local", "local");
    readonly CodexChannel channel = new(cli, picker: false);
    CodexTurn? active;
    CancellationTokenSource? ordinaryCancellation;
    public CodexCli Cli => cli;
    internal CodexChannel Channel => channel;
    internal Func<string, string, CodexModelChoice?>? SavedChoice { get; set; }
    internal Func<string, CodexModelChoice?>? NewChatChoice { get; set; }
    public ProviderScope DefaultScope => Local;
    public bool RetainsConnectionForGameplay => true;
    public string DisplayName => "Codex";
    public string HistoryName => "Local Codex";
    public IDestinationChannel Connection => channel;
    public IDestinationChannel Gameplay => channel;
    public IDestinationChannel OpenPicker() => new CodexChannel(cli, picker: true);
    internal string DefaultWorkingDirectory => Path.GetFullPath(Path.Combine(dataDirectory, "codex-workspace"));
    string InputDirectory => Path.Combine(temporaryDirectory ?? dataDirectory, "codex-input");
    public string EnsureDefaultWorkingDirectory() => Directory.CreateDirectory(DefaultWorkingDirectory).FullName;
    public Task<IReadOnlyList<ProviderAgent>> ListAgentsAsync(IDestinationChannel picker, ProviderScope scope, CancellationToken token) =>
        Task.FromResult<IReadOnlyList<ProviderAgent>>([new("local", "Local Codex")]);
    public string? ParseConversationId(string input) => Guid.TryParseExact(input.Trim(), "D", out var id) ? id.ToString("D") : null;
    public UiMessage DescribeProgress(ServiceProgress progress) => progress.Kind == "introduction" ? UiMessage.Resource("IntroduceProvider", DisplayName) : progress.Phase == ServicePhase.WaitingForResponse
        ? UiMessage.Resource("WaitProviderAck", DisplayName) : UiMessage.Resource("SendProviderCheck", DisplayName);

    public Task<string?> PrepareCreationAsync(ChatSelection selection, bool explicitCreation, string directory, CancellationToken token)
    {
        if (!explicitCreation) throw UiMessage.Resource("CodexCreateExplicit").AsException(text => new DestinationUnavailableException(text));
        return Task.FromResult(selection.WorkingDirectory);
    }

    public async Task<CreatedConversation> CreateConversationAsync(ServiceCoordinator services, ProviderScope scope,
        string? preparation, TimeSpan timeout, CancellationToken token, Action<ServiceProgress> progress)
    {
        if (preparation == null || !Path.IsPathFullyQualified(preparation) || !Directory.Exists(preparation))
            throw UiMessage.Resource("ChooseCodexFolder").AsException(text => new DestinationUnavailableException(text));
        // The outstanding start owns a lost reply. An idle-process failure would hide the creation outcome.
        channel.Exchanging = true;
        try
        {
            var thread = await channel.StartThreadAsync(scope, preparation, NewChatChoice?.Invoke(scope.AccountOrEndpoint), token);
            return new(thread, RequiresPersistenceCheck: true);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidDataException or KeyNotFoundException or JsonException)
        {
            if (channel.NeedsRecovery) await channel.ReleaseAsync(CancellationToken.None);
            throw UiMessage.Resource("MessageDetail", UiMessage.WithDetail("CodexCreateUncertain", ex), UiMessage.Resource("ChooseNewExplicit")).AsException(text => new DestinationUnavailableException(text));
        }
        finally { channel.Exchanging = false; }
    }

    public Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, CancellationToken token,
        Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null) =>
        ExchangeAsync(request, checkpoint, null, progress, token);

    public async Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint,
        Action<ResponseContent> progress, CancellationToken token)
    {
        if (ordinaryCancellation != null) throw UiMessage.Resource("CodexPending").AsException(text => new IOException(text));
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token);
        ordinaryCancellation = operation;
        var receipt = request;
        try
        {
            return await ExchangeAsync(request, update => { checkpoint(update); receipt = update; }, progress, null, operation.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && operation.IsCancellationRequested)
        {
            var failure = receipt.MessageId != null ? OrdinaryTurnFailure.ReplyInterrupted :
                receipt.MayHaveSent ? OrdinaryTurnFailure.ReplyUnconfirmed : OrdinaryTurnFailure.CancelledBeforeSend;
            throw new OrdinaryTurnException(failure, DisplayName);
        }
        finally { ordinaryCancellation = null; }
    }

    public Task DiscardUserDraftAsync(ServiceRequest request, CancellationToken token) => Task.CompletedTask;
    public bool CancelOrdinary()
    {
        if (ordinaryCancellation == null) return false;
        active?.RequestInterrupt();
        ordinaryCancellation.Cancel();
        return true;
    }

    async Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint,
        Action<ResponseContent>? response, Action<ServiceProgress>? progress, CancellationToken token)
    {
        if (active != null || request.Scope != channel.Scope || request.ConversationId == null || request.ConversationId != channel.ThreadId)
            throw UiMessage.Resource("NoCodexSession").AsException(text => new IOException(text));
        var rpc = channel.Rpc;
        var choice = SavedChoice?.Invoke(request.Scope.AccountOrEndpoint, request.ConversationId);
        var selected = channel.FindModel(choice?.Model ?? channel.CurrentModel);
        if (choice != null && (selected == null || choice.Effort != null && !selected.Efforts.Contains(choice.Effort)))
            throw new OrdinaryTurnException(OrdinaryTurnFailure.ModelUnavailable, DisplayName);
        if (request.ImageBytes != null && selected?.SupportsImages == false)
            throw new OrdinaryTurnException(OrdinaryTurnFailure.ImageUnsupported, DisplayName);
        using var image = request.ImageBytes == null ? null : await StageImageAsync(request, token);
        if (!await channel.IsIdleAsync(token)) throw new OrdinaryTurnException(OrdinaryTurnFailure.GenerationInProgress, DisplayName);
        var turn = active = new(rpc, request, checkpoint, response, progress);
        channel.Exchanging = true;
        try { return await turn.RunAsync(image?.Name, choice, token); }
        finally { active = null; channel.Exchanging = false; }
    }

    internal void CleanStagedImages()
    {
        if (!Directory.Exists(InputDirectory)) return;
        try
        {
            DurableHistory.NoLinks(InputDirectory);
            foreach (var file in Directory.EnumerateFiles(InputDirectory))
            {
                if (Path.GetExtension(file) is not (".png" or ".jpg") ||
                    !Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _)) continue;
                try
                {
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                    // Closing this exclusive handle removes an orphan. In-use inputs remain with their reader.
                    using var orphan = new FileStream(file, new FileStreamOptions {
                        Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.None, Options = FileOptions.DeleteOnClose });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Retry at the next startup. */ }
    }

    async Task<FileStream> StageImageAsync(ServiceRequest request, CancellationToken token)
    {
        var folder = Directory.CreateDirectory(InputDirectory).FullName;
        var path = Path.Combine(folder, Guid.NewGuid().ToString("N") + (request.ImageMime == "image/jpeg" ? ".jpg" : ".png"));
        var file = new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite,
            Share = FileShare.Read | FileShare.Delete, Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose });
        try
        {
            await file.WriteAsync(request.ImageBytes!, token);
            await file.FlushAsync(token);
            return file;
        }
        catch { file.Dispose(); throw; }
    }
}

internal sealed class CodexChannel(CodexCli cli, bool picker) : IDestinationChannel
{
    CodexRpc? rpc;
    public CodexRpc Rpc => rpc is { Closed: false } current ? current : throw UiMessage.Resource("CodexLocalStopped").AsException(text => new IOException(text));
    public ProviderScope? Scope { get; private set; }
    public string? ThreadId { get; private set; }
    string? title, cwd, runtimeStatus;
    internal string? CurrentModel { get; private set; }
    internal string? CurrentEffort { get; private set; }
    internal IReadOnlyList<CodexModel> Models { get; private set; } = [];
    internal CodexModelChoice? DefaultChoice { get; private set; }
    internal CodexModel? FindModel(string? name) => Models.FirstOrDefault(entry => entry.Name == name || entry.Id == name);
    bool provisional;
    public bool NeedsRecovery => rpc?.Closed == true;
    public event Action? Failed;
    public bool ShowSignIn() => throw UiMessage.Resource("CodexLoginRefresh").AsException(text => new DestinationUnavailableException(text));
    public async Task<PickerSignInResult> SignInToPickerAsync(CancellationToken token)
    {
        try
        {
            await cli.LoginAsync(token);
            token.ThrowIfCancellationRequested();
            await ReleaseAsync(token);
            return new(PickerSignInState.Recheck, UiMessage.Resource("CodexLoggedOut"));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new(PickerSignInState.Cancelled, UiMessage.Resource("CodexLoginCancelled"));
        }
    }
    public void HideSignIn() { }

    public async Task InitializeAsync(CancellationToken token)
    {
        if (rpc is { Closed: false }) return;
        var path = await cli.FindAsync(token);
        rpc = new(path);
        try
        {
            await rpc.InitializeAsync(token);
            var result = await rpc.CallAsync("account/read", new { refreshToken = false }, token);
            var account = result.GetProperty("account");
            if (account.ValueKind != JsonValueKind.Null)
            {
                var identity = result.Field("userId") ?? account.Field("email")?.ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(identity))
                    throw UiMessage.Resource("CodexNoAccount").AsException(text => new DestinationUnavailableException(text));
                Scope = CodexProvider.Local with { AccountOrEndpoint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))) };
                Models = await CodexModel.ListAsync(rpc, token);
                if (picker)
                {
                    var config = (await rpc.CallAsync("config/read", new { includeLayers = false }, token)).GetProperty("config");
                    var model = FindModel(config.Field("model")) ?? Models.FirstOrDefault(m => m.IsDefault) ?? Models.FirstOrDefault(m => !m.Hidden);
                    DefaultChoice = model?.ChoiceFor(config.Field("model_reasoning_effort"));
                }
            }
            rpc.Notification += Observe;
            rpc.Ended += Ended;
        }
        catch { await ReleaseAsync(token); throw; }
    }

    void Ended()
    {
        // An active exchange owns its failure checkpoint; FinishOperation reports the broken pipe.
        if (!Exchanging) Failed?.Invoke();
    }
    internal bool Exchanging { get; set; }
    void Observe(string method, JsonElement data)
    {
        if (ThreadId == null || data.Field("threadId") != ThreadId) return;
        if (method == "thread/status/changed") runtimeStatus = data.GetProperty("status").Field("type");
        if (method == "thread/name/updated") title = data.Field("threadName") ?? title;
        if (method == "thread/settings/updated" && data.TryGetProperty("threadSettings", out var settings))
        {
            CurrentModel = settings.Field("model") ?? CurrentModel;
            CurrentEffort = settings.Field("effort");
        }
    }

    public async Task<DestinationView?> OpenAsync(ProviderScope scope, string? id, CancellationToken token, Action<UiMessage>? status = null)
    {
        if (Scope == null) return new("signIn", [], null, true, null);
        if (scope != Scope && !(picker && scope == CodexProvider.Local))
            throw UiMessage.Resource("CodexAccountMismatch").AsException(text => new DestinationUnavailableException(text));
        if (picker) return await ListAsync(token);
        if (id != null && ThreadId != id)
        {
            status?.Invoke(UiMessage.Resource("OpenCodexChat"));
            JsonElement result;
            try { result = await Rpc.CallAsync("thread/resume", new { threadId = id, excludeTurns = true }, token); }
            catch (CodexRpcException ex) when (!ex.WriterConflict) { throw UiMessage.Resource("CodexNoResume").AsException(text => new DestinationUnavailableException(text)); }
            Bind(result.GetProperty("thread"), id);
            CurrentModel = result.Field("model");
            CurrentEffort = result.Field("reasoningEffort");
        }
        return View();
    }

    internal async Task<string> StartThreadAsync(ProviderScope scope, string folder, CodexModelChoice? choice, CancellationToken token)
    {
        if (scope != Scope || picker) throw UiMessage.Resource("ChooseCodexAccount").AsException(text => new DestinationUnavailableException(text));
        var result = await Rpc.CallAsync("thread/start", new { cwd = folder, ephemeral = false, model = choice?.Model,
            config = choice?.Effort is { } effort ? new { model_reasoning_effort = effort } : null }, token);
        Bind(result.GetProperty("thread"), null);
        provisional = true;
        CurrentModel = result.Field("model");
        CurrentEffort = result.Field("reasoningEffort");
        return ThreadId!;
    }

    void Bind(JsonElement thread, string? expected)
    {
        var id = thread.Field("id");
        if (!Guid.TryParseExact(id, "D", out _) || expected != null && id != expected)
            throw UiMessage.Resource("CodexThreadId").AsException(text => new InvalidDataException(text));
        ThreadId = id;
        title = thread.Field("name") ?? id;
        cwd = thread.Field("cwd");
        runtimeStatus = thread.GetProperty("status").Field("type");
    }

    internal async Task NameNewThreadAsync(string id, CancellationToken token)
    {
        if (ThreadId != id || picker) throw UiMessage.Resource("CodexRenameChanged").AsException(text => new IOException(text));
        await Rpc.CallAsync("thread/name/set", new { threadId = id, name = ServiceCoordinator.SuggestedTitle }, token);
        title = ServiceCoordinator.SuggestedTitle;
    }

    public async Task<bool> IsIdleAsync(CancellationToken token)
    {
        // Fresh, unmaterialized threads cannot be read back before their first input.
        if (provisional) return runtimeStatus == "idle";
        var result = await Rpc.CallAsync("thread/read", new { threadId = ThreadId, includeTurns = false }, token);
        var thread = result.GetProperty("thread");
        return thread.Field("id") == ThreadId && thread.GetProperty("status").Field("type") == "idle" && runtimeStatus != "active";
    }

    DestinationView View() => Scope == null ? new("signIn", [], null, true, null) :
        new("signedIn", ThreadId == null ? [] : [new(ThreadId, title ?? ThreadId, cwd)], ThreadId, ThreadId == null, title);

    async Task<DestinationView> ListAsync(CancellationToken token)
    {
        var chats = new Dictionary<string, ChatChoice>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            var result = await Rpc.CallAsync("thread/list", new { cursor, currentAccountOnly = true, useStateDbOnly = true,
                sourceKinds = new[] { "cli", "vscode", "appServer" }, modelProviders = Array.Empty<string>() }, token);
            foreach (var thread in result.GetProperty("data").EnumerateArray())
                if (thread.Field("id") is { } id)
                    chats[id] = new(id, thread.Field("name") is { Length: > 0 } name ? name : id, thread.Field("cwd"),
                        thread.Field("model"), thread.Field("reasoningEffort"));
            cursor = result.Field("nextCursor");
            if (cursor != null && !seen.Add(cursor)) throw UiMessage.Resource("CodexChatCursor").AsException(text => new InvalidDataException(text));
        } while (cursor != null);
        return new("signedIn", chats.Values.ToArray(), null, true, null);
    }

    public Task<DestinationView> ReadAsync(CancellationToken token) => Task.FromResult(View());

    public async Task ReleaseAsync(CancellationToken token)
    {
        var old = rpc;
        rpc = null;
        Scope = null;
        ThreadId = title = cwd = runtimeStatus = CurrentModel = CurrentEffort = null;
        provisional = false;
        Models = [];
        DefaultChoice = null;
        if (old == null) return;
        old.Ended -= Ended;
        old.Notification -= Observe;
        await old.CloseAsync();
    }
    public void Dispose()
    {
        if (rpc == null) return;
        rpc.Ended -= Ended;
        rpc.Dispose();
        rpc = null;
    }
}
