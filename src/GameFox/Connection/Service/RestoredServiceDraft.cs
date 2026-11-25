using System.Text.Json;
using System.Text.RegularExpressions;

internal sealed record RestoredServiceDraft(string? Id, string Key, string Text)
{
    public bool IsRequestedIntroduction => Id == null && Normalize(Text) == Normalize(ServiceCoordinator.Introduction);
    // Project only the retired service request from the recovery record.
    sealed record Record(ServiceSection? ServiceJournal);
    sealed record ServiceSection(ServiceRequest? Pending);

    public async Task<bool> MatchesLocalRequestAsync(string directory, CancellationToken token)
    {
        var records = Path.Combine(directory, "recovery-records");
        if (!Guid.TryParseExact(Id, "N", out _) || !Guid.TryParseExact(Key, "D", out _) ||
            !Directory.Exists(records)) return false;
        var words = Normalize(Text);
        foreach (var folder in Directory.EnumerateDirectories(records).OrderDescending(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var stream = File.OpenRead(Path.Combine(folder, "receipt.json"));
                var record = await JsonSerializer.DeserializeAsync<Record>(stream, cancellationToken: token);
                if (record?.ServiceJournal?.Pending is { Kind: "connection", ConversationId: null, Text: not null } request &&
                    request.Id == Id && Normalize(request.Text) == words) return true;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // An unreadable record grants no ownership.
            }
        }
        return false;
    }

    static string Normalize(string text) => Regex.Replace(text.Trim(), @"\s+", " ");
}
