using System.Net;
using System.Net.Http;
using System.Text.Json;

internal sealed class OpenClawMediaFailure(ImageNotice notice) : IOException(notice.Render())
{
    internal ImageNotice Notice => notice;
    const int MaxDiagnosticBytes = 4096;
    static readonly TimeSpan DiagnosticTimeout = TimeSpan.FromSeconds(3);

    static string? KnownReasonKey(string? code) => code switch
    {
        "outside-allowed-folders" => "OutsideMedia",
        "blocked-local-file" => "BlockedFile",
        "file-not-found" => "NoFile",
        "artifact-file-expired" => "FileExpired",
        "invalid-file" => "FileInvalid",
        "not-a-file" => "NotFile",
        "unsupported-format" or "unsupported-media-type" => "MediaUnsupported",
        "file-too-large" => "FileTooBig",
        "invalid-reference" => "BadRef",
        "delivery-failed" => "MediaDeliveryFailed",
        _ => null
    };

    internal static ImageNotice AttachmentReason(string? code) =>
        new("AttachmentUnavailable", DetailKey: KnownReasonKey(code) ?? "MediaDeliveryFailed");

    internal static async Task<OpenClawMediaFailure> FromResponseAsync(HttpClient http, HttpRequestMessage original,
        HttpResponseMessage failed, bool assistantMedia, CancellationToken token)
    {
        string? detail = null, detailKey = null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(DiagnosticTimeout);
        try
        {
            var error = await ReadJsonAsync(failed.Content, budget.Token);
            detail = error.Field("detail") ?? error.Field("message") ?? error.Field("error") ?? error.Member("error").Field("message");
            if (assistantMedia && failed.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Gone)
            {
                // The byte route can conceal several failures behind 404. Query availability with the same reader and message scope.
                using var request = new HttpRequestMessage(HttpMethod.Get, original.RequestUri!.AbsoluteUri + "&meta=1");
                request.Headers.Authorization = original.Headers.Authorization;
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, budget.Token);
                if (response.IsSuccessStatusCode)
                {
                    var metadata = await ReadJsonAsync(response.Content, budget.Token);
                    if (metadata.Member("available").ValueKind == JsonValueKind.False)
                    {
                        var reason = metadata.Field("reason");
                        if (!string.IsNullOrWhiteSpace(reason)) detail = reason;
                        else if (string.IsNullOrWhiteSpace(detail)) detailKey = KnownReasonKey(metadata.Field("code"));
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException) { }
        token.ThrowIfCancellationRequested();
        return new(GatewayResponseImages.DescribeFailure("OpenClaw", failed.StatusCode, detail, detailKey));
    }

    static async Task<JsonElement> ReadJsonAsync(HttpContent content, CancellationToken token)
    {
        if (content.Headers.ContentLength is 0 or > MaxDiagnosticBytes) return default;
        try
        {
            await content.LoadIntoBufferAsync(MaxDiagnosticBytes, token);
            using var stream = await content.ReadAsStreamAsync(token);
            return await JsonSerializer.DeserializeAsync<JsonElement>(stream, cancellationToken: token);
        }
        catch (JsonException) { return default; }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded) { return default; }
    }
}
