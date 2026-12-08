using System.Text.Json;

internal sealed record CodexModelChoice(string Model, string? Effort);

internal sealed record CodexModel(string Id, string Name, string Label, string? DefaultEffort, string[] Efforts,
    bool SupportsImages, bool Hidden, bool IsDefault)
{
    public override string ToString() => Label;

    internal CodexModelChoice ChoiceFor(string? effort) =>
        new(Name, Efforts.Contains(effort) ? effort : DefaultEffort);

    internal static async Task<IReadOnlyList<CodexModel>> ListAsync(CodexRpc rpc, CancellationToken token)
    {
        var result = new Dictionary<string, CodexModel>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            var page = await rpc.CallAsync("model/list", new { cursor, includeHidden = true }, token);
            foreach (var item in page.GetProperty("data").EnumerateArray())
            {
                if (item.Field("id") is not { Length: > 0 } id) continue;
                var name = item.Field("model") ?? id;
                var efforts = item.TryGetProperty("supportedReasoningEfforts", out var levels)
                    ? levels.EnumerateArray().Select(level => level.Field("reasoningEffort")).OfType<string>().Distinct().ToArray() : [];
                var vision = !item.TryGetProperty("inputModalities", out var modes) || modes.EnumerateArray().Any(mode => mode.GetString() == "image");
                result[name] = new(id, name, item.Field("displayName") ?? name, item.Field("defaultReasoningEffort"), efforts, vision,
                    item.TryGetProperty("hidden", out var hidden) && hidden.ValueKind == JsonValueKind.True,
                    item.TryGetProperty("isDefault", out var preferred) && preferred.ValueKind == JsonValueKind.True);
            }
            cursor = page.Field("nextCursor");
            if (cursor != null && !seen.Add(cursor)) throw UiMessage.Resource("CodexCursor").AsException(text => new InvalidDataException(text));
        } while (cursor != null);
        return result.Values.ToArray();
    }
}
