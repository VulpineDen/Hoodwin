internal sealed record ServiceRequest(string Id, string Kind, string ContextKey, string Text,
    string? ConversationId, bool MayHaveSent = false, string? MessageId = null, IReadOnlyList<string>? BaselineIds = null,
    string? ImageName = null, string? ImageMime = null)
{
    public ProviderScope Scope { get; init; } = ChatGptProvider.SignedInAccount;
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
internal enum OrdinaryTurnFailure { ReplyUnconfirmed, GenerationInProgress, ObservationInterrupted, ReplyInterrupted }
internal sealed class OrdinaryTurnException(OrdinaryTurnFailure failure) : IOException(Describe(failure))
{
    public OrdinaryTurnFailure Failure { get; } = failure;
    internal static string Describe(OrdinaryTurnFailure failure) => failure switch {
        OrdinaryTurnFailure.ReplyUnconfirmed => "Reply unconfirmed. ChatGPT may have received this message.",
        OrdinaryTurnFailure.GenerationInProgress => "ChatGPT was still responding. This message was not sent.",
        OrdinaryTurnFailure.ReplyInterrupted => "The message was submitted. Its reply could not be confirmed.",
        OrdinaryTurnFailure.ObservationInterrupted => "Observation stopped when the conversation changed.",
        _ => throw new ArgumentOutOfRangeException(nameof(failure))
    };
}
internal sealed class SavedChatUnavailableException() : IOException(Guidance)
{
    internal const string Guidance = "The saved chat could not be found. Use Choose or create chat to create a new chat or select an existing one.";
}
internal interface IServiceBrowser
{
    Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, CancellationToken token, Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null);
}
