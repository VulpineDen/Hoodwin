using System.Net;
using System.Net.Http;
using System.Text.Json;

internal sealed class OpenClawMediaFailure(string message) : IOException(message)
{
    const int MaxDiagnosticBytes = 4096;
    static readonly TimeSpan DiagnosticTimeout = TimeSpan.FromSeconds(3);

    static string? KnownReason(string? code) => code switch
    {
        "outside-allowed-folders" => "Outside allowed folders",
        "blocked-local-file" => "Blocked local file",
        "file-not-found" => "File not found",
        "artifact-file-expired" => "The attachment has expired",
        "invalid-file" => "Invalid file",
        "not-a-file" => "Not a file",
        "unsupported-format" or "unsupported-media-type" => "Unsupported media format",
        "file-too-large" => "File too large for delivery",
        "invalid-reference" => "Invalid attachment reference",
        "delivery-failed" => "Attachment delivery failed",
        _ => null
    };

    internal static string AttachmentReason(string? code) =>
        "Attachment unavailable · OpenClaw · " + (KnownReason(code) ?? "Attachment delivery failed");

    internal static async Task<OpenClawMediaFailure> FromResponseAsync(HttpClient http, HttpRequestMessage original,
        HttpResponseMessage failed, bool assistantMedia, CancellationToken token)
    {
        string? detail = null;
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
                        detail = string.IsNullOrWhiteSpace(reason) ? KnownReason(metadata.Field("code")) ?? detail : reason;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException) { }
        token.ThrowIfCancellationRequested();
        return new(GatewayResponseImages.DescribeFailure("OpenClaw", failed.StatusCode, detail));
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
