internal sealed record ServiceRequest(string Id, string Kind, string ContextKey, string Text,
    string? ConversationId, bool MayHaveSent = false, string? MessageId = null,
    string? ImageName = null, string? ImageMime = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool BaselineCaptured { get; init; }
    // Older receipts stored an array, including an empty array for a new conversation.
    // Only its presence matters when loading those receipts.
    [System.Text.Json.Serialization.JsonPropertyName("BaselineIds")]
    public System.Text.Json.JsonElement LegacyBaseline
    {
        init { if (value.ValueKind == System.Text.Json.JsonValueKind.Array) BaselineCaptured = true; }
    }
    public ProviderScope Scope { get; init; } = ChatGptProvider.SignedInAccount;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? OpenClawSessionId { get; init; }
    // Text stays literal in the journal. Only a newly admitted user turn supplies a prefix.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? GeneratedPrefix { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string SubmittedText => GameMessagePrefix.Combine(GeneratedPrefix, Text);
    [System.Text.Json.Serialization.JsonIgnore] public string? ReplaceDraftKey { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public string? IntroductionMessageId { get; init; }
    // Image payloads never enter either application journal.
    [System.Text.Json.Serialization.JsonIgnore] public byte[]? ImageBytes { get; init; }
    // Ordinary receipt recovery must remember an explicit local-history deletion.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExcludeFromHistory { get; init; }
}
internal sealed record ServiceReceipt(string ConversationId, string MessageId, string? AgentName = null);
internal enum ServicePhase { Preparing, WaitingForSend, Sending, ConfirmingSubmission, WaitingForResponse, Recovering }
internal sealed record ServiceProgress(string Kind, ServicePhase Phase);
internal sealed class ServiceResponseException(string message) : IOException(message);
internal sealed class UnsentImageException : IOException
{
    internal static UnsentImageException For(UiMessage detail) => new(UiMessage.Resource("NotSentPrefix", detail));
    UnsentImageException(UiMessage notice) : base(notice.ToString()) => notice.AttachTo(this);
}
internal enum OrdinaryTurnFailure { ReplyUnconfirmed, GenerationInProgress, ObservationInterrupted, ReplyInterrupted, ImageUnsupported, CancelledBeforeSend, ModelUnavailable, DraftTooLarge }
internal sealed class OrdinaryTurnException : IOException
{
    internal OrdinaryTurnException(OrdinaryTurnFailure failure, string provider = "ChatGPT")
        : this(failure, DescribeMessage(failure, provider)) { }

    OrdinaryTurnException(OrdinaryTurnFailure failure, UiMessage message) : base(message.ToString())
    {
        Failure = failure;
        message.AttachTo(this);
    }

    public OrdinaryTurnFailure Failure { get; }
    internal static string Describe(OrdinaryTurnFailure failure, string provider = "ChatGPT") =>
        DescribeMessage(failure, provider).ToString();

    static UiMessage DescribeMessage(OrdinaryTurnFailure failure, string provider) => failure switch {
        OrdinaryTurnFailure.ReplyUnconfirmed => UiMessage.Resource("MayHaveSent", provider),
        OrdinaryTurnFailure.GenerationInProgress => UiMessage.Resource("AlreadyResponding", provider),
        OrdinaryTurnFailure.ReplyInterrupted => UiMessage.Resource("ReplyUnconfirmed"),
        OrdinaryTurnFailure.ObservationInterrupted => UiMessage.Resource("ObservedChatChanged"),
        OrdinaryTurnFailure.ImageUnsupported => UiMessage.Resource("ModelNoImages"),
        OrdinaryTurnFailure.DraftTooLarge => UiMessage.Resource("DraftLimit", provider),
        OrdinaryTurnFailure.ModelUnavailable => UiMessage.Resource("ModelUnavailable"),
        OrdinaryTurnFailure.CancelledBeforeSend => UiMessage.Resource("CancelBeforeSend"),
        _ => throw new ArgumentOutOfRangeException(nameof(failure))
    };
}
internal sealed class SavedChatUnavailableException : IOException
{
    public SavedChatUnavailableException() : base(Guidance) => UiMessage.Resource("LostSavedChat").AttachTo(this);
    internal static string Guidance => UiLanguage.Get("LostSavedChat");
}
internal interface IServiceBrowser
{
    Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, CancellationToken token, Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null);
}
