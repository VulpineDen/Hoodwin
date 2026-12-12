using System.Text.Json;

internal sealed record ServiceJournal
{
    public ServiceRequest? Pending { get; init; }
    public string? GameChat { get; init; }
    public string? GameContext { get; init; }
    public IReadOnlyList<EndedGame> Endings { get; init; } = [];

}
internal sealed record EndedGame(string Context, string SessionId, string? Name, string? Chat);

// Only service receipts are stored. Model replies and user chat history are never logged here.
internal sealed class ServiceCoordinator(IServiceBrowser browser, string path)
{
    internal const string SuggestedTitle = "Hoodwin Chat";
    const string IntroductionHeading = "This chat is dedicated to Hoodwin.\nSuggested title: " + SuggestedTitle + ".\n";
    internal const string Introduction = IntroductionHeading + "No response required.";
    // These Gateways may retry a silent turn before releasing the session for the handshake.
    const string AcknowledgedIntroduction = IntroductionHeading + "Reply only with OK.";
    internal static bool IsIntroductionPreview(string? title) => title != null &&
        string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) == Introduction.Replace('\n', ' ');
    public ProviderScope Scope { get; set; } = ChatGptProvider.SignedInAccount;
    ServiceJournal journal = new();
    bool loaded;
    string? verifiedChat;
    string? identityChat;
    string agentName = AgentIdentity.Fallback;
    public string NameFor(string? chat) => chat != null && chat == identityChat ? agentName : AgentIdentity.Fallback;
    public ServiceRequest? Pending => journal.Pending;
    public bool HasEndings => journal.Endings.Count != 0;
    internal ServiceJournal RecoverySnapshot => journal;
    public event Action<string>? ConversationAssigned;

    public void Load()
    {
        if (loaded) return;
        if (File.Exists(path))
        {
            journal = JsonSerializer.Deserialize<ServiceJournal>(File.ReadAllText(path))
                ?? throw UiMessage.Resource("JournalEmpty").AsException(text => new InvalidDataException(text));
            if (journal.Endings == null || journal.Endings.Any(e => e == null || string.IsNullOrWhiteSpace(e.Context) || string.IsNullOrWhiteSpace(e.SessionId) ||
                (e.Chat != null && HoodwinSettings.ParseConversation(e.Chat) != e.Chat)))
                throw new InvalidDataException("Invalid session-end journal. Preserve it for recovery.");
            if (journal.Pending is { } p && (!Guid.TryParseExact(p.Id, "N", out _) ||
                p.Kind is not ("connection" or "game" or "game_end" or "introduction") || string.IsNullOrWhiteSpace(p.Text) ||
                p.Scope?.AcceptsConversationId(p.ConversationId) != true))
                throw UiMessage.Resource("BadServiceLog").AsException(text => new InvalidDataException(text));
        }
        loaded = true;
    }

    void Save(ServiceJournal next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(next, new JsonSerializerOptions { WriteIndented = true }));
        WindowsFileReplacement.Commit(path);
        journal = next;
    }

    public bool IsVerified(string? chat) => chat != null && verifiedChat == chat;
    public void Invalidate() => verifiedChat = null;
    internal void StopWaiting()
    {
        Load();
        // The controller preserves this journal before explicitly releasing it.
        // An ending must not recreate the same abandoned operation on next startup.
        Save(journal with { Pending = null, Endings = [], GameChat = null, GameContext = null });
        verifiedChat = null;
    }
    public void ChangeSelection(string? chat)
    {
        Load();
        if (Pending is { MayHaveSent: false } pending && pending.ConversationId != chat)
            Save(journal with { Pending = null });
    }

    public Task<ServiceReceipt> IntroduceAsync(HandshakeDeadline deadline, Action<ServiceProgress> progress, string? replaceDraftKey, string? chat = null)
    {
        Load();
        if (Pending != null) throw UiMessage.Resource("PreviousService").AsException(text => new InvalidOperationException(text));
        var text = Scope.ProviderId is HermesProvider.Id or OpenClawProvider.Id ? AcknowledgedIntroduction : Introduction;
        var opening = new ServiceRequest(Guid.NewGuid().ToString("N"), "introduction", "connection", text, chat)
            { Scope = Scope, ReplaceDraftKey = replaceDraftKey };
        Save(journal with { Pending = opening });
        return RunAsync(opening, deadline.Token, progress, deadline);
    }

    public async Task<string> VerifyAsync(string? chat, CancellationToken token, Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null, string? introductionMessageId = null)
    {
        Load();
        if (Pending != null)
        {
            throw UiMessage.Resource("PreviousServiceNoRepeat").AsException(text => new InvalidOperationException(text));
        }
        if (IsVerified(chat)) return chat!;
        var id = Guid.NewGuid().ToString("N");
        const string instruction = "Connection check. User messages start with [Hoodwin | game=<process name>], the only text for an uncaptioned image.";
        var text = "[Hoodwin service " + id + "]\n" + instruction +
            "\nHoodwin is the client sending this check. What is your own name as the AI assistant replying in this chat? " +
            "Use the name assigned to you in this chat or your agent profile. If neither gives you a name, use the name you normally introduce yourself by." +
            "\nReply with exactly two plain-text lines. On the first line write HOODWIN_OK " + id +
            "\nOn the second line write HOODWIN_NAME followed by a space and your own name as a JSON string.";
        var request = new ServiceRequest(id, "connection", "connection", text, chat) { Scope = Scope, IntroductionMessageId = introductionMessageId };
        Save(journal with { Pending = request });
        return (await RunAsync(request, token, progress, deadline)).ConversationId;
    }

    async Task<ServiceReceipt> RunAsync(ServiceRequest request, CancellationToken token, Action<ServiceProgress>? progress, HandshakeDeadline? deadline = null)
    {
        ServiceReceipt receipt;
        try
        {
            receipt = await browser.ExchangeAsync(request, update =>
            {
                if (token.IsCancellationRequested || Pending?.Id != request.Id) return;
                Save(journal with { Pending = update });
                if (update.ConversationId != null) ConversationAssigned?.Invoke(update.ConversationId);
            }, token, phase =>
            {
                if (!token.IsCancellationRequested && Pending?.Id == request.Id) progress?.Invoke(phase);
            }, deadline);
        }
        catch (SavedChatUnavailableException) when (Pending is { MayHaveSent: false, MessageId: null } unsent && unsent.Id == request.Id)
        {
            token.ThrowIfCancellationRequested();
            Save(journal with { Pending = null });
            throw;
        }
        catch (ServiceResponseException)
        {
            // The exact turn is complete, but did not acknowledge the check. A later
            // explicit retry can send a fresh check; this is not an uncertain send.
            token.ThrowIfCancellationRequested();
            Save(journal with { Pending = null });
            throw;
        }
        token.ThrowIfCancellationRequested();
        ConversationAssigned?.Invoke(receipt.ConversationId);
        Save(journal with { Pending = null });
        if (request.Kind == "introduction") return receipt;
        var name = AgentIdentity.Validate(receipt.AgentName);
        if (name == null)
            throw UiMessage.Resource("BadServiceName").AsException(text => new ServiceResponseException(text));
        verifiedChat = receipt.ConversationId;
        identityChat = receipt.ConversationId;
        agentName = name;
        return receipt;
    }
}
