using System.Collections.Frozen;
using System.Text.Json;

internal sealed class HandshakeTimeoutException : IOException
{
    public const string ReasonCode = "handshake_timeout";
    public TimeSpan Timeout { get; }
    readonly UiMessage description;
    public override string Message => description.ToString();

    public HandshakeTimeoutException(TimeSpan? timeout = null)
    {
        Timeout = timeout ?? HandshakeDeadline.Timeout;
        var seconds = Timeout.TotalSeconds;
        var limit = seconds == 1 ? UiMessage.Resource("HandshakeSecond") :
            UiMessage.Resource("HandshakeLimit", seconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        description = UiMessage.Resource("MessageDetail", limit, UiMessage.Resource("NoResend"));
        description.AttachTo(this);
    }
}

internal sealed class HandshakeDeadline
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(HandshakeLimits.IntroductionTimeoutSeconds);
    private readonly CancellationTokenSource _timer;
    private readonly CancellationToken _caller;

    private HandshakeDeadline(CancellationTokenSource timer, CancellationToken caller, TimeSpan duration)
    {
        _timer = timer;
        Token = timer.Token;
        _caller = caller;
        Duration = duration;
        DeadlineUnixMilliseconds = DateTimeOffset.UtcNow.Add(duration).ToUnixTimeMilliseconds();
    }

    public CancellationToken Token { get; }
    public TimeSpan Duration { get; }
    public long? DeadlineUnixMilliseconds { get; private set; }
    public bool Expired => Token.IsCancellationRequested && !_caller.IsCancellationRequested;

    internal void ConfirmSubmission()
    {
        _timer.CancelAfter(System.Threading.Timeout.InfiniteTimeSpan);
        DeadlineUnixMilliseconds = null;
    }

    public static async Task<T> RunAsync<T>(Func<HandshakeDeadline, Task<T>> action,
        CancellationToken cancellationToken, TimeSpan? timeoutOverride = null)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var deadline = new HandshakeDeadline(timer, cancellationToken, timeoutOverride ?? Timeout);
        timer.CancelAfter(deadline.Duration);
        try
        {
            var result = await action(deadline);
            deadline.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (deadline.Expired)
        {
            throw new HandshakeTimeoutException(deadline.Duration);
        }
    }
}

internal sealed record ConnectionFailure(string ReasonCode, string Phase, string? RequestId, string Kind,
    long ElapsedMilliseconds, bool MayHaveSent, bool MessageIdKnown, string? AdapterState = null,
    string? AdapterReason = null, int? BrowserErrorCode = null, int? NavigationErrorCode = null);

// Failure diagnostics are content-free even when an adapter returns unexpected
// strings. No exception messages, page text, conversation IDs, URLs or paths enter
// this file. Logging failure never replaces the original actionable error.
internal static class ConnectionFailureLog
{
    public const int MaxEntries = 64;
    public const int MaxBytes = 64 * 1024;
    const int MaxReportedElapsedMs = 86_400_000;
    static readonly object s_gate = new();
    static readonly FrozenSet<string> s_reasons = new[] { "handshake_timeout", "adapter_error", "acknowledgement_missing",
        "request_not_observed", "cancelled", "browser_unavailable", "navigation_failed", "checkpoint_failed",
        "transport_error", "operation_not_active", "comparison_unavailable", "comparison_timeout", "send_not_ready",
        "image_upload_timeout", "missing_baseline", "saved_chat_unavailable", "unknown" }.ToFrozenSet(StringComparer.Ordinal);
    static readonly FrozenSet<string> s_states = new[] { "baseline", "absent", "prepared", "clicked", "complete", "waiting",
        "submitted", "not_ready", "error", "comparison", "comparison_dismissed", "comparison_absent", "unknown" }.ToFrozenSet(StringComparer.Ordinal);
    static readonly FrozenSet<string> s_adapterReasons = new[] { "wrong_origin", "wrong_chat", "ambiguous_image_message", "ambiguous_message",
        "comparison_requires_anchor", "comparison_skip_unavailable", "unexpected_acknowledgement", "new_chat_route_changed",
        "generation_in_progress", "composer_missing", "composer_form_missing", "existing_attachment", "existing_draft",
        "not_an_image_draft", "attachment_remove_control_missing", "draft_ownership_lost", "image_bytes_unavailable",
        "file_input_missing", "unsupported_image_type", "image_payload_too_large", "invalid_action", "image_ownership_lost",
        "image_upload_failed", "draft_changed", "inactive_operation", "operation_not_active", "operation_mismatch",
        "baseline_changed", "submitted_request_missing", "unowned_message", "send_already_dispatched", "unexpected_new_message",
        "handshake_deadline_expired", "history_boundary_missing", "history_boundary_unavailable", "unknown" }.ToFrozenSet(StringComparer.Ordinal);
    static readonly JsonSerializerOptions s_json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    sealed record Entry(DateTimeOffset TimestampUtc, ConnectionFailure Failure);

    public static string AdapterReasonCode(string? reason) => reason != null && s_adapterReasons.Contains(reason) ? reason : "unknown";
    internal static string AdapterStateCode(string? state) => state != null && s_states.Contains(state) ? state : "unknown";

    static ConnectionFailure Safe(ConnectionFailure entry) => new(
        s_reasons.Contains(entry.ReasonCode) ? entry.ReasonCode : "unknown",
        Enum.TryParse<ServicePhase>(entry.Phase, out var phase) && Enum.IsDefined(phase) ? phase.ToString() : "Unknown",
        Guid.TryParseExact(entry.RequestId, "N", out var request) ? request.ToString("N") : null,
        entry.Kind is "connection" or "introduction" or "game" or "game_end" or "user" ? entry.Kind : "unknown",
        Math.Clamp(entry.ElapsedMilliseconds, 0, MaxReportedElapsedMs), entry.MayHaveSent, entry.MessageIdKnown,
        entry.AdapterState == null ? null : AdapterStateCode(entry.AdapterState),
        entry.AdapterReason == null ? null : AdapterReasonCode(entry.AdapterReason),
        entry.BrowserErrorCode, entry.NavigationErrorCode);

    public static bool Write(string privateDirectory, ConnectionFailure failure)
    {
        lock (s_gate)
        {
            try
            {
                Directory.CreateDirectory(privateDirectory);
                var path = Path.Combine(privateDirectory, "connection-errors.jsonl");
                var entries = new List<Entry>();
                if (File.Exists(path) && new FileInfo(path).Length <= MaxBytes)
                {
                    foreach (var line in File.ReadLines(path))
                    {
                        try
                        {
                            var old = JsonSerializer.Deserialize<Entry>(line, s_json);
                            if (old?.Failure != null) entries.Add(new(old.TimestampUtc, Safe(old.Failure)));
                        }
                        catch (JsonException) { }
                    }
                }
                entries.Add(new(DateTimeOffset.UtcNow, Safe(failure)));
                var lines = entries.TakeLast(MaxEntries).Select(entry => JsonSerializer.Serialize(entry, s_json)).ToList();
                var content = System.Text.Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n");
                while (content.Length > MaxBytes && lines.Count > 1)
                {
                    lines.RemoveAt(0);
                    content = System.Text.Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n");
                }
                using (var stream = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.Write(content);
                    stream.Flush(flushToDisk: true);
                }
                WindowsFileReplacement.Commit(path);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return false;
            }
        }
    }

    public static bool WriteOnce(string privateDirectory, Exception exception, ConnectionFailure failure)
    {
        const string Marker = "Hoodwin.ConnectionFailureLogged";
        if (exception.Data[Marker] is true) return true;
        if (!Write(privateDirectory, failure)) return false;
        exception.Data[Marker] = true;
        return true;
    }
}
