internal sealed record HistoryOrigin(string? Provider = null, string? User = null, string? Game = null)
{
    public ProviderScope Scope { get; init; } = ChatGptProvider.SignedInAccount;
}

internal static class GameMessagePrefix
{
    public static string ForProcess(string? processName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processName);
        return $"[Hoodwin | game={processName}]";
    }

    public static string Combine(string? prefix, string text) =>
        prefix == null ? text : text.Length == 0 ? prefix : prefix + " " + text;
}

internal sealed class ChatTurn(string id, string chat, string text, string? generatedPrefix = null)
{
    public string Id { get; } = id;
    public string Chat { get; private set; } = chat;
    public string Text { get; private set; } = text;
    public string? GeneratedPrefix { get; private set; } = generatedPrefix;
    public string DisplayText(bool hidePrefix) => hidePrefix ? Text : GameMessagePrefix.Combine(GeneratedPrefix, Text);
    public string Response { get; set; } = "";
    public bool ResponseMarkdown { get; set; }
    public ResponseImage[] ResponseImages { get; set; } = [];
    public bool GenerationComplete { get; set; }
    internal ActivitySignal Activity { get; private set; }
    internal void ClearActivity() => Activity = default;
    internal string? ActivityText(string fallbackName) => Activity.Describe(AgentName ?? fallbackName);
    internal string ProgressText(string fallbackName) => ActivityText(fallbackName) ?? UiLanguage.Format("WaitingForAgent", AgentName ?? fallbackName);
    public bool Complete { get; set; }
    // Complete ends the local row. Failure distinguishes it from a received reply.
    public OrdinaryTurnFailure? Failure { get; set; }
    public string ProviderDisplayName => Origin?.Scope.ProviderId switch { CodexProvider.Id => "Codex", HermesProvider.Id => "Hermes", OpenClawProvider.Id => "OpenClaw", _ => "ChatGPT" };
    public string? FailureText => Failure is { } failure ? OrdinaryTurnException.Describe(failure, ProviderDisplayName) : null;
    public bool Submitted { get; set; }
    public string? ImageName { get; set; }
    public bool TextResident { get; private set; } = true;
    public string? TextFile { get; private set; }
    public DurableHistory.TextSource? ArchiveSource { get; private set; }
    bool _archiveMetadataLoaded;
    public bool DiscardOnComplete { get; set; }
    public bool ArchiveExcluded { get; set; }
    public bool Saved { get; set; }
    public bool SessionOnly { get; set; }
    public HistoryOrigin? Origin { get; set; }
    public string? AgentName { get; set; }
    internal UiMessage? SubmissionNotice { get; set; }
    public string? SubmissionError => SubmissionNotice?.ToString();
    public ResponseImage? SentImage { get; set; }
    public long MediaBytes => (SentImage?.ResidentBytes ?? 0) + ResponseImages.Sum(i => i.ResidentBytes);
    public void ReleaseText() { Text = ""; Response = ""; TextResident = false; }
    public void RecordSpill(string? file, bool evictText)
    {
        TextFile = file;
        if (evictText) ReleaseText();
    }
    public void SetArchivePage(DurableHistory.TextSource source, bool loaded)
    {
        ArchiveSource = source;
        _archiveMetadataLoaded = loaded;
        if (!loaded) ReleaseText();
    }
    public void RestoreText(string question, string answer) { Text = question; Response = answer; TextResident = true; }
    public void RestoreArchive(ChatTurn saved)
    {
        RestoreText(saved.Text, saved.Response);
        if (_archiveMetadataLoaded) return;
        GeneratedPrefix = saved.GeneratedPrefix;
        Failure = saved.Failure;
        Submitted = saved.Submitted;
        GenerationComplete = saved.GenerationComplete;
        Origin = saved.Origin; ResponseMarkdown = saved.ResponseMarkdown; AgentName = saved.AgentName;
        ImageName = saved.ImageName; SentImage = saved.SentImage; ResponseImages = saved.ResponseImages;
        _archiveMetadataLoaded = true;
    }
    public void ReleaseMedia() { SentImage = null; ResponseImages = []; }
    public void ReleaseHistory()
    {
        ReleaseText();
        ReleaseMedia();
        ArchiveSource = null;
        TextFile = null;
    }
    public bool ApplyResponse(ResponseContent response, ResponseImage[] images, bool observeActivity = true)
    {
        var previousActivity = Activity;
        bool generationFinished = GenerationComplete || response.GenerationComplete;
        if (!observeActivity || Complete || generationFinished) ClearActivity();
        else if (response.Activity is { Kind: not AgentActivity.Waiting } active) Activity = active;
        else
        {
            if (response.Activity is { } end && (end.ItemId == null || end.ItemId == Activity.ItemId)) ClearActivity();
            if (Activity.Kind != AgentActivity.Writing && Response != response.Text && !string.IsNullOrWhiteSpace(response.Text))
                Activity = new(AgentActivity.Writing);
        }
        if (Response == response.Text && ResponseMarkdown == response.Markdown &&
            ResponseImages.SequenceEqual(images) && GenerationComplete == generationFinished) return previousActivity != Activity;
        Response = response.Text;
        ResponseMarkdown = response.Markdown;
        ResponseImages = images;
        GenerationComplete = generationFinished;
        return true;
    }
    public void BindToChat(string chat, string? agentName)
    {
        Chat = chat;
        AgentName = agentName;
        SubmissionNotice = null;
    }
    // Exact submitted payload; completed media may move into the temporary session store.
    [System.Text.Json.Serialization.JsonIgnore]
    public byte[]? ImageBytes { get => SentImage?.Bytes; init => SentImage = value == null ? null : new("sent", "ready", value); }
}
